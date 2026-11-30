using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace FanHud
{
    /// <summary>
    /// 主板 RGB 后端：反射加载技嘉官方 RgbMotherboard.dll，直接下发灯效。
    /// 必须以管理员身份运行（SMBCtrl 需要 access_io_port）。
    ///
    /// 关键事实（2026-11-11 实测，见 out\rgbdiag.log）：
    ///   bInit=True, MB_Id=I_B760_REF2, LedCtrlBy=IT5711, bCtrlFromUsb=True
    ///   LedIdv4=538968159, LedFuncType=2, uChipId=4
    ///   RGBs=null 是正常的（非主路径）
    ///   下发入口：Apply(12) -> coll97.AdvnacedSetMode4(lstParam, iSpecial)
    /// </summary>
    internal class RgbBackend
    {
        const string GccDir = @"C:\Program Files\GIGABYTE\Control Center";
        const string ProbeDir = GccDir + @"\Lib\GBT_rgbMotherboard_UC";
        const string CommDir = GccDir + @"\Lib\COMMDLL";

        object _mb;
        Type _mbType;
        Type _paramType;
        readonly List<string> _log = new List<string>();
        int[] _ledTypes = new int[0];

        public bool Ready { get; private set; }
        public string DeviceName { get; private set; }
        public string MbIdName { get; private set; }
        public string LedCtrlName { get; private set; }
        public int ZoneCount { get; private set; }
        public bool Elevated { get; private set; }
        public string LastError { get; private set; }
        public IList<string> Log { get { return _log; } }

        void L(string s)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + " " + s;
            _log.Add(line);
            try
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fanhud.log"),
                    line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        public bool Init()
        {
            try
            {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                Elevated = new System.Security.Principal.WindowsPrincipal(id)
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
                L("elevated = " + Elevated);

                // DLL 搜索目录：必须 SetDefaultDllDirectories 否则 AddDllDirectory 不生效
                Native.SetDefaultDllDirectories(Native.LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
                foreach (var d in new[] { ProbeDir, CommDir, GccDir })
                    TryAddDllDir(d);

                // 预加载依赖（顺序很重要）
                string[] deps =
                {
                    CommDir + @"\GBT_Comm_Fun.dll",
                    CommDir + @"\RgbCommon.dll",
                    CommDir + @"\RGBFI.dll",
                    CommDir + @"\MB.CPNT.dll",
                    CommDir + @"\Newtonsoft.Json.dll",
                };
                foreach (var p in deps)
                {
                    try { Assembly.LoadFrom(p); L("preload " + System.IO.Path.GetFileName(p)); }
                    catch (Exception ex) { L("preload FAIL " + System.IO.Path.GetFileName(p) + ": " + ex.Message); }
                }

                var asm = Assembly.LoadFrom(ProbeDir + @"\RgbMotherboard.dll");
                _mbType = asm.GetType("RgbMotherboard.RGB_Motherboard");
                if (_mbType == null) { LastError = "RGB_Motherboard 类型未找到"; return false; }

                _paramType = Assembly.LoadFrom(CommDir + @"\RgbCommon.dll").GetType("RgbCommon.LEDParam");
                if (_paramType == null) { LastError = "LEDParam 类型未找到"; return false; }

                _mb = Activator.CreateInstance(_mbType);
                L("RGB_Motherboard 实例已创建");

                // bInit 判定
                var bInit = Get<bool>("bInit");
                DeviceName = Get<string>("DeviceName") ?? "";
                MbIdName = EnumName("MB_Id");
                LedCtrlName = EnumName("LedCtrlBy");
                int bCtrlFromUsb = Get<bool>("bCtrlFromUsb") ? 1 : 0;
                int ledIdv4 = Get<int>("LedIdv4");

                L(string.Format("bInit={0} MB_Id={1} LedCtrlBy={2} Usb={3} LedIdv4={4} Device={5}",
                    bInit, MbIdName, LedCtrlName, bCtrlFromUsb, ledIdv4, DeviceName));

                if (!bInit)
                {
                    LastError = "bInit=false（SMBCtrl 初始化失败）";
                    L(LastError);
                    return false;
                }
                if (MbIdName == "UnknownMB")
                {
                    LastError = "主板未识别（MB_Id=UnknownMB，需管理员权限读 SMBus）";
                    L(LastError);
                    return false;
                }

                // 分区数量与 ledType：来自 lstLayout（divsmap.xml 解析结果），
                // 这是 AdvnacedSetMode4 循环的真实依据（lstMapp.Count）。
                // 实测本机 lstLayout = 4 项，ledType = 3,4,4,4。
                try
                {
                    var fLayout = _mbType.GetField("lstLayout",
                        BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public);
                    var lay = fLayout != null ? fLayout.GetValue(_mb) as IList : null;
                    if (lay != null && lay.Count > 0)
                    {
                        ZoneCount = lay.Count;
                        _ledTypes = new int[lay.Count];
                        for (int i = 0; i < lay.Count; i++)
                        {
                            var t = lay[i].GetType();
                            var pl = t.GetProperty("led_type",
                                BindingFlags.Public | BindingFlags.Instance);
                            object v = pl != null ? pl.GetValue(lay[i], null) : null;
                            _ledTypes[i] = v == null ? 1 : Convert.ToInt32(v);
                        }
                        L("lstLayout = " + ZoneCount + "  ledTypes = " + string.Join(",", Array.ConvertAll(_ledTypes, x => x.ToString())));
                    }
                }
                catch (Exception ex) { L("lstLayout 读取失败: " + ex.Message); }

                if (ZoneCount <= 0)
                {
                    var json = _mbType.GetMethod("GetLedSetting").Invoke(_mb, null) as string;
                    ZoneCount = CountJsonArray(json);
                    L("lstLayout 不可用，回退 GetLedSetting 计数 = " + ZoneCount);
                }
                if (ZoneCount <= 0)
                {
                    ZoneCount = 7;
                    _ledTypes = new int[] { 3, 4, 4, 4, 4, 4, 4 };
                    L("ZoneCount 最终回退为 " + ZoneCount);
                }

                Ready = true;
                LastError = null;
                L("Ready, zones = " + ZoneCount);
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.GetBaseException().Message;
                L("Init 异常: " + ex);
                return false;
            }
        }

        static void TryAddDllDir(string d)
        {
            try { if (System.IO.Directory.Exists(d)) Native.AddDllDirectory(d); }
            catch { }
        }

        static int CountJsonArray(string json)
        {
            if (string.IsNullOrEmpty(json)) return 0;
            int depth = 0, count = 0;
            bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '"' && (i == 0 || json[i - 1] != '\\')) inStr = !inStr;
                if (inStr) continue;
                if (c == '{') { if (depth == 1) count++; depth++; }
                else if (c == '}') depth--;
            }
            return count;
        }

        /// <summary>各区灯型（来自 lstLayout[i].led_type，本机 = 3,4,4,4）。</summary>
        public int[] LedTypes { get { return _ledTypes; } }

        /// <summary>下发统一灯效到全部区。返回 null 表示成功，否则是错误说明。</summary>
        public string Apply(int ledMode, int argb, int briLv, int spLv)
        {
            return ApplyPerZone(null, argb, null, null, ledMode, briLv, spLv);
        }

        /// <summary>
        /// 下发灯效，允许每区不同的 ledMode / briLv / spLv（GCC 的 InitAllRainbowEffect 就是这种形态）。
        /// modes/briLvs/spLvs 为 null 或长度不足时用 fallback* 补齐。
        /// </summary>
        public string ApplyPerZone(int[] modes, int argb, int[] briLvs, int[] spLvs,
                                   int fallbackMode, int fallbackBri, int fallbackSp)
        {
            if (!Ready) return LastError ?? "RGB 未就绪";
            try
            {
                // 构造 List<LEDParam>
                var listType = typeof(List<>).MakeGenericType(_paramType);
                var list = (IList)Activator.CreateInstance(listType);

                for (int i = 0; i < ZoneCount; i++)
                {
                    int mode = (modes != null && i < modes.Length) ? modes[i] : fallbackMode;
                    int bri = (briLvs != null && i < briLvs.Length) ? briLvs[i] : fallbackBri;
                    int sp = (spLvs != null && i < spLvs.Length) ? spLvs[i] : fallbackSp;

                    var p = Activator.CreateInstance(_paramType);
                    SetProp(p, "ledMode", mode);
                    SetProp(p, "ledColor0", argb);
                    SetProp(p, "ledColor1", argb);
                    SetProp(p, "ledColor2", argb);
                    // 驱动侧：IsValid_Brightness 要求 0..9 且 LedBrightness[9]==LedBrightness[8]，
                    // Valid_Speed 要求 0..9。GCC 的 UI 0..4 会 ×2 后落在这里，所以有效上限 8。
                    SetProp(p, "briLv", Math.Max(0, Math.Min(8, bri)));
                    SetProp(p, "spLv", Math.Max(0, Math.Min(8, sp)));
                    SetProp(p, "ledType", i < _ledTypes.Length ? _ledTypes[i] : 1);
                    SetProp(p, "devIdx", i);
                    list.Add(p);
                }

                // 写私有字段 lstParam
                var fld = _mbType.GetField("lstParam",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (fld == null) { L("lstParam 字段未找到"); return "内部字段缺失"; }
                fld.SetValue(_mb, list);
                L("lstParam 写入 " + list.Count + " 项");

                // Apply(12) = USB 通道 AdvnacedSetMode4(lstParam, iSpecial)
                var apply = _mbType.GetMethod("Apply", new[] { typeof(int) });
                var r = apply.Invoke(_mb, new object[] { 12 });
                L("Apply(12) = " + r);

                // 保存：GCC 的 set_adv 只做 SaveSetting(1) = SaveUsdata2Xml()。
                // bit1(2) 会写 MCU flash（coll97.SaveSetting），拖动滑块时高频写会磨损，
                // 且观察不到任何灯效差异 ⇒ 与 GCC 保持一致，只写 usdata2。
                try
                {
                    var save = _mbType.GetMethod("SaveSetting", new[] { typeof(int) });
                    if (save != null) { save.Invoke(_mb, new object[] { 1 }); L("SaveSetting(1) ok"); }
                }
                catch (Exception ex) { L("SaveSetting 失败: " + ex.GetBaseException().Message); }

                return null;
            }
            catch (Exception ex)
            {
                var be = ex.GetBaseException();
                L("Apply 异常: " + be);
                return be.Message;
            }
        }

        /// <summary>
        /// GCC 的「全彩 / All-Rainbow」默认形态：按灯型给每区不同效果
        /// （ucRGB_Motherboard.InitAllRainbowEffect：ledType 1/3/6/8 → mode9 sp8；4/9 → mode34 sp6；0/7 → mode0 sp0）。
        /// 走 set_all_rainbow 的同一条路：sInfo JSON + Apply(3)。
        /// 本机 ledType = 3,4,4,4 ⇒ 区0 = 循环(9)/sp8，区1-3 = 数字波(34)/sp6。
        /// </summary>
        public string ApplyAllRainbow(int argb)
        {
            if (!Ready) return LastError ?? "RGB 未就绪";
            var modes = new int[ZoneCount];
            var sps = new int[ZoneCount];
            var bris = new int[ZoneCount];
            for (int i = 0; i < ZoneCount; i++)
            {
                int t = i < _ledTypes.Length ? _ledTypes[i] : 1;
                if (t == 1 || t == 3 || t == 6 || t == 8) { modes[i] = 9; sps[i] = 8; bris[i] = 8; }
                else if (t == 4 || t == 9) { modes[i] = 34; sps[i] = 6; bris[i] = 8; }
                else if (t == 0 || t == 7) { modes[i] = 0; sps[i] = 0; bris[i] = 8; }
                else { modes[i] = 34; sps[i] = 6; bris[i] = 8; }
            }
            L("ApplyAllRainbow modes = " + string.Join(",", Array.ConvertAll(modes, x => x.ToString()))
              + " sp = " + string.Join(",", Array.ConvertAll(sps, x => x.ToString())));
            return ApplyPerZone(modes, argb, bris, sps, 34, 8, 6);
        }

        /// <summary>兼容旧调用：uint 颜色。</summary>
        public bool SetAll(int ledMode, uint argb, int spLv, int briLv)
        {
            var err = Apply(ledMode, unchecked((int)argb), briLv, spLv);
            if (err != null) { LastError = err; return false; }
            return true;
        }

        /// <summary>
        /// 波浪三条独立通路（绕开 Apply(12)，与 GCC 的 set_wave1/set_wave2/set_sw_wave1 一致）。
        /// 走 Apply(501)/502：内部 StopScnTasks → StopDigitalLedEffect → TurnOffLed → SetLedEffect(N)
        ///   本机 MB_Id=I_B760_REF2(35) 不在大表里 ⇒ else 分支 wave1=9(Wava1) / wave2=10(Wave2)
        /// 走 Apply(503)：Start_SWaveMode1(0, 5, 8, -1)
        /// 注意：这三条通路的速度/亮度/颜色都是驱动内固定值，不受滑块影响（GCC 同样如此）。
        /// </summary>
        public bool SetWave(WaveKind kind)
        {
            if (!Ready) { LastError = LastError ?? "RGB 未就绪"; return false; }
            try
            {
                var apply = _mbType.GetMethod("Apply", new[] { typeof(int) });
                int opt = kind == WaveKind.Wave1 ? 501 : kind == WaveKind.Wave2 ? 502 : 503;
                var r = apply.Invoke(_mb, new object[] { opt });
                L("Apply(" + opt + ") = " + r);

                if (kind != WaveKind.SwWave)
                {
                    try
                    {
                        var save = _mbType.GetMethod("SaveSetting", new[] { typeof(int) });
                        if (save != null) save.Invoke(_mb, new object[] { 1 });
                    }
                    catch (Exception ex) { L("SaveSetting(1) 失败: " + ex.GetBaseException().Message); }
                }
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.GetBaseException().Message;
                L("SetWave 异常: " + ex.GetBaseException().Message);
                return false;
            }
        }

        public enum WaveKind { Wave1, Wave2, SwWave }

        public void Free()
        {
            try
            {
                if (_mb != null && _mbType != null)
                {
                    var m = _mbType.GetMethod("Free", BindingFlags.Public | BindingFlags.Instance);
                    if (m != null) m.Invoke(_mb, null);
                }
            }
            catch { }
            _mb = null;
            Ready = false;
        }

        void SetProp(object o, string name, int val)
        {
            var p = _paramType.GetProperty(name,
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (p != null && p.CanWrite) p.SetValue(o, val, null);
        }

        T Get<T>(string prop)
        {
            try
            {
                var p = _mbType.GetProperty(prop,
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                object v = null;
                if (p != null && p.CanRead) v = p.GetValue(_mb, null);
                else
                {
                    var f = _mbType.GetField(prop,
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase);
                    if (f != null) v = f.GetValue(_mb);
                }
                if (v == null) return default(T);
                return (T)Convert.ChangeType(v, typeof(T));
            }
            catch { return default(T); }
        }

        string EnumName(string prop)
        {
            try
            {
                var p = _mbType.GetProperty(prop,
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                object v = p != null ? p.GetValue(_mb, null)
                        : _mbType.GetField(prop, BindingFlags.Public | BindingFlags.NonPublic
                                                | BindingFlags.Instance | BindingFlags.IgnoreCase)?.GetValue(_mb);
                return v == null ? "<null>" : v.ToString();
            }
            catch (Exception ex) { return "<err " + ex.GetBaseException().Message + ">"; }
        }
    }

    internal static class Native
    {
        public const uint LOAD_LIBRARY_SEARCH_DEFAULT_DIRS = 0x00001000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetDefaultDllDirectories(uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr AddDllDirectory(string lpPathName);
    }
}
