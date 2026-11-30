# FanHud · 技嘉主板 RGB 灯效 + GPU 监控悬浮窗

一个常驻桌面右上角的悬浮小窗，用来直接控制**技嘉主板 RGB 灯效**（含接在主板 ARGB 口上的风扇灯），
同时监控 GPU 温度、风扇转速与功耗。

技术路线：反射加载技嘉官方 `RgbMotherboard.dll`，直接调用其内部 `Apply()` 接口下发灯效，
**不打开 GCC 界面、不依赖 GCC 常驻运行**。GCC 只作为「提供那几个 DLL」的安装前提存在。

> 只支持带技嘉 RGB 控制器的主板（`LedCtrlBy` 为 `IT5711` / `IT86xx_ARGB` / `IT8295` / `PCH_IO` 这一类）。
> 开发与实测机型：**Gigabyte B760M GAMING X WIFI6E DDR4 GEN5**（`MB_Id=120`，`I_B760_REF2`，4 个灯区，`ledType=3,4,4,4`）。
> 其它型号大概率能用，但灯区数量、ledType 组合、可用效果 ID 都可能不同——见 [兼容性](#兼容性)。

![screenshot](docs/screenshot.png)

> **直接下载**：[Releases · v1.0.0](https://github.com/lryxFantasy/fanhud/releases/tag/v1.0.0)
> —— 里面有编好的 `FanHud.exe` 与 `FanHudLaunch.exe`，不用装编译器。
> 下载后请先看 [前提](#前提)，没装 GIGABYTE Control Center 是跑不起来的。

---

## 目录

- [它做了什么](#它做了什么)
- [前提](#前提)
- [编译](#编译)
- [运行](#运行)
- [界面说明](#界面说明)
- [效果 ID 对照表](#效果-id-对照表)
- [实现要点：下发链路](#实现要点下发链路)
- [实现要点：关屏灭灯](#实现要点关屏灭灯)
- [实现要点：无 UAC 弹窗的引导器](#实现要点无-uac-弹窗的引导器)
- [试过、确认不可用的路子](#试过确认不可用的路子)
- [排错](#排错)
- [兼容性](#兼容性)
- [文件清单](#文件清单)
- [许可](#许可)

---

## 它做了什么

| 能力 | 说明 |
| --- | --- |
| 灯效切换 | 16 个效果按钮，点一下立即下发到主板全部灯区 |
| 颜色 | 9 个预设色（红/橙/黄/绿/青/蓝/紫/粉/白），`00RRGGBB` |
| 亮度 / 速度 | 各 5 档（UI `0..4`，下发时 `×2` 成驱动要求的 `0,2,4,6,8`），松手 350 ms 后防抖下发 |
| 关屏灭灯 | 显示器进 DPMS 关闭或被拔线时自动压成全灭，亮屏自动恢复原效果 |
| GPU 监控 | `nvidia-smi` 每 2 秒读温度 / 风扇 % / 功耗，温度 ≥65 ℃ 变橙、≥80 ℃ 变红 |
| 单实例 | 重复双击只保留第一个窗口，后启动的会把它提到前台再退出 |
| 桌面挂件 | 不置顶、不进任务栏、不进 Alt+Tab；被「显示桌面」(Win+D) 最小化时自动回来 |

---

## 前提

### 1. 必须装过 GIGABYTE Control Center

程序本身不带技嘉的 DLL。它从 GCC 的安装目录里加载：

```
C:\Program Files\GIGABYTE\Control Center\Lib\GBT_rgbMotherboard_UC\RgbMotherboard.dll
C:\Program Files\GIGABYTE\Control Center\Lib\COMMDLL\GBT_Comm_Fun.dll
C:\Program Files\GIGABYTE\Control Center\Lib\COMMDLL\RgbCommon.dll
C:\Program Files\GIGABYTE\Control Center\Lib\COMMDLL\RGBFI.dll
C:\Program Files\GIGABYTE\Control Center\Lib\COMMDLL\MB.CPNT.dll
C:\Program Files\GIGABYTE\Control Center\Lib\COMMDLL\Newtonsoft.Json.dll
```

路径写死在 `RgbBackend.cs` 顶部的三个常量里（`GccDir` / `ProbeDir` / `CommDir`）。
GCC 装在别处就改这三行。预加载顺序不要动——`RgbCommon.dll` 必须在 `RgbMotherboard.dll` 之前进内存。

### 2. 必须管理员权限

灯效下发要走 SMBus 的 IO 端口，Windows 只给管理员。**没有提权时** `SMBCtrl.dll` 的
`LibInitial()` 直接返回 `0x10DD`，`bInit` 恒 `false`，所有灯效操作静默失效。

程序不会因此崩溃或白屏：标题栏会变成「需管理员权限」，点按钮弹提示。

### 3. GPU 监控需要 nvidia-smi

读 `%SystemRoot%\System32\nvidia-smi.exe`（NVIDIA 驱动自带）。没有就静默降级，数据行显示 `--`，
不影响灯效功能。A 卡 / 核显用户就只能用灯效部分。

---

## 编译

只需要 **.NET Framework 4.8** + 系统自带的 MSBuild，不需要 Visual Studio，也不需要装 .NET SDK。

```bat
:: 主程序
"%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe" FanHud.csproj ^
  -p:Configuration=Release -p:Platform=x64

:: 引导器（可选，见下文）
cd launcher
"%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe" FanHudLaunch.csproj ^
  -p:Configuration=Release -p:Platform=x64
```

或者直接双击 `build.cmd`，两个一起编，产物都落到 `out\`。

**关于 C# 7.3**：本项目的 `<LangVersion>` 是 7.3。老旧机器上 .NET Framework 自带的 `csc.exe`
可能只认到 C# 5，会报 `error CS1617: 选项 "7.3" 对 /langversion 无效`。
这时把 `FANHUD_CSC_DIR` 环境变量指向任意一个带 `csc.exe` 的新编译器目录即可（例如
`%ProgramFiles%\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn`），
csproj 会自动使用它：

```bat
set FANHUD_CSC_DIR=C:\Program Files\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn
build.cmd
```

不设这个变量就用 MSBuild 自带的编译器——在装有 VS 2022 或较新 Windows SDK 的机器上本来就够用。
（这套 `FANHUD_CSC_DIR` 开关是为了让仓库不带任何机器私有路径。）

产物：

```
out\FanHud.exe         主程序（约 135 KB，x64，requireAdministrator）
out\FanHudLaunch.exe   引导器（约 100 KB，x64，asInvoker，见下）
```

`out\` 和 `obj2\` 都在 `.gitignore` 里，不会进版本库。

---

## 运行

三种启动方式，按需要选：

| 方式 | 行为 |
| --- | --- |
| 双击 `out\FanHud.exe` | 弹一次 UAC，点「是」即可 |
| 双击 `out\FanHudLaunch.exe` | **不弹 UAC**，静默提权后拉起主程序（原理见下文） |
| 快捷方式指向 `FanHudLaunch.exe` | 同上，适合放启动目录/任务栏 |

窗口默认出现在工作区右上角，拖顶部 18 px 的标题条可以移动，右上角 `×` 关闭。

---

## 界面说明

| 区域 | 内容 |
| --- | --- |
| 顶栏 | 状态点（青=就绪 / 橙=异常）+ `LED` 标识 + 主板型号与灯区数（初始化完成后才显示）+ `关屏灭灯` 勾选框 |
| 数据行 | GPU 温度 / 风扇转速 % / 功耗 W，2 秒刷新 |
| 效果 | 16 个效果胶囊按钮，见下表 |
| 颜色 | 9 个圆形色块 |
| 亮度 | 0–4 滑块 |
| 速度 | 0–4 滑块 |
| Toast | 底部浮出的操作反馈（「已应用」/「已关屏灭灯」/失败原因），1.5 秒后淡出 |

`关屏灭灯` 勾选框**默认开启**。取消勾选后显示器休眠不再影响灯效。

---

## 效果 ID 对照表

`Effects` 表在 `MainWindow.xaml.cs`，逐条对齐 GCC 的 `LoadPatternBtn(rgbType=4)` 与
`Collection_8297.AdvnacedSetMode4`。**`ledMode` 2/3/5/6/7/10 和 22–32 在 `AdvnacedSetMode4`
里是空 case（什么都不发），所以故意不放进界面。**

| 界面名 | ledMode | 内部 LMode | 通路 |
| --- | --- | --- | --- |
| 静态 | 0 | Static | `Apply(12)` |
| 呼吸 | 1 | Pulse | `Apply(12)` |
| 闪烁 | 4 | Flash | `Apply(12)` |
| 双闪 | 11 | DFlash | `Apply(12)` |
| 循环 | 9 | Cycle | `Apply(12)` |
| 波浪 | — | — | `Apply(503)` → `Start_SWaveMode1(0,5,8,-1)` |
| 波浪1 | — | — | `Apply(501)` → MCU `Wava1` |
| 波浪2 | — | — | `Apply(502)` → MCU `Wava2` |
| 数字波 | 34 | DigitalWave | `Apply(12)` |
| 数字A | 12 | StarSlide (101) | `Apply(12)` |
| 数字B | 13 | Meteor (102) | `Apply(12)` |
| 数字C | 14 | Shaking (103) | `Apply(12)` |
| 数字D | 16 | Recover (105) | `Apply(12)` |
| 数字E | 17 | DoubleMeteor (106) | `Apply(12)` |
| 数字F | 18 | ColorStack (107) | `Apply(12)` |
| 数字G | 19 | ColorRain (109) | `Apply(12)` |
| 关闭 | 8 | Static + 亮度 0 + 颜色黑 | `Apply(12)` |

GCC 的 DigitalA–DigitalG 跳过 15，这里保持一致。

**三种「波浪」不受亮度/速度滑块影响**——那是驱动内部固定值（`Start_SWaveMode1(0,5,8,-1)`）。
GCC 里也一样，不是 bug。

---

## 实现要点：下发链路

### 数据结构（逆向所得）

```csharp
// RgbCommon.LEDParam
public int ledMode    { get; set; }   // 效果 ID
public int ledColor0  { get; set; }   // 0x00RRGGBB
public int ledColor1  { get; set; }
public int ledColor2  { get; set; }
public int spLv       { get; set; }   // 速度档
public int briLv      { get; set; }   // 亮度档
public int ledType    { get; set; }   // 灯区类型，来自 lstLayout[i].led_type
public int devIdx     { get; set; }   // 灯区下标
```

### 初始化

`RgbBackend.Init()` 的步骤（顺序不能变）：

1. `SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_DEFAULT_DIRS)` —— **不调这句 `AddDllDirectory` 不生效**
2. `AddDllDirectory` 三个目录（`ProbeDir` / `CommDir` / `GccDir`）
3. 按序预加载 `GBT_Comm_Fun.dll` → `RgbCommon.dll` → `RGBFI.dll` → `MB.CPNT.dll` → `Newtonsoft.Json.dll`
4. `Assembly.LoadFrom(ProbeDir + "\RgbMotherboard.dll")`，反射取 `RgbMotherboard.RGB_Motherboard`
5. `Activator.CreateInstance`（构造函数内部会自己 `Initial()`）
6. 读 `bInit` / `DeviceName` / `MB_Id` / `LedCtrlBy` / `bCtrlFromUsb` / `LedIdv4`
7. 读私有字段 `lstLayout` 拿灯区数与每区 `led_type`；拿不到就退 `GetLedSetting` 的 JSON 计数；再拿不到按 7 区兜底

实测日志（`out\fanhud.log`）：

```
bInit=True, MB_Id=I_B760_REF2, LedCtrlBy=IT5711, bCtrlFromUsb=True
LedIdv4=538968159, LedFuncType=2, uChipId=4
lstLayout = 4  ledTypes = 3,4,4,4
```

`RGBs=null` 是正常的，不是主路径。

### 下发

```csharp
var list = new List<LEDParam>();
for (int i = 0; i < ZoneCount; i++) {
    var p = new LEDParam();
    p.ledMode  = mode;
    p.ledColor0 = p.ledColor1 = p.ledColor2 = argb;
    p.briLv    = Math.Max(0, Math.Min(8, bri));   // 驱动侧合法域 0..9，但 8 == 9 的效果，取 8 安全
    p.spLv     = Math.Max(0, Math.Min(8, sp));
    p.ledType  = ledTypes[i];
    p.devIdx   = i;
    list.Add(p);
}
mbType.GetField("lstParam", NonPublic|Instance).SetValue(mb, list);
mbType.GetMethod("Apply", new[]{typeof(int)}).Invoke(mb, new object[]{ 12 });  // USB 通道
mbType.GetMethod("SaveSetting", new[]{typeof(int)}).Invoke(mb, new object[]{ 1 });
```

`Apply(3)`（GCC 界面走的那条）按 `LedCtrlBy` 分流到 `mcu8295.jsAdvancedSetMode` / `SetIoLedMode` /
`coll97.AdvnacedSetMode`；`Apply(12)` 则固定走 USB 的 `coll97.AdvnacedSetMode4(lstParam, iSpecial)`。
本机 `bCtrlFromUsb=True`，所以用 12。

**`SaveSetting` 只传 1、不传 2。** bit1(2) 会写 MCU flash，拖滑块时高频写有磨损风险，
而实测写与不写灯效没有任何差异。GCC 的 `set_adv` 同样只做 `SaveSetting(1)`（即 `SaveUsdata2Xml()`）。

### 每区不同效果

`ApplyPerZone(modes[], argb, briLvs[], spLvs[], fallbackMode, fallbackBri, fallbackSp)` 允许逐区指定，
null 或长度不足的位置用 fallback 补。界面上目前没用到，但 `ApplyAllRainbow()` 用它复刻了 GCC
「全彩/All-Rainbow」的默认形态：

| ledType | 效果 | sp |
| --- | --- | --- |
| 1 / 3 / 6 / 8 | 9（循环） | 8 |
| 4 / 9 | 34（数字波） | 6 |
| 0 / 7 | 0（静态） | 0 |

---

## 实现要点：关屏灭灯

`DisplayWatcher.cs`。两条判据**取与**——任一说不亮就当灭灯（宁可多灭一次，也不留一屋子灯对着黑屏）：

1. **`GUID_CONSOLE_DISPLAY_STATE`** `{6FE69556-704A-47A0-8F24-C28D936FDA47}`
   `RegisterPowerSettingNotification` 注册到 FanHud 自己的窗口句柄（它本来就收得到全部消息，不必另建窗口）。
   收到 `WM_POWERBROADCAST / PBT_POWERSETTINGCHANGE` 时读 `POWERBROADCAST_SETTING.Data`
   —— 结构是 `{ GUID PowerSetting(16B); DWORD DataLength(4B); BYTE Data[1]; }`，
   所以 `Marshal.ReadInt32(lParam, 20)`：`0`=灭、`1`=亮、`2`=变暗（按亮处理）。
   事件驱动、零轮询。
2. **`nvidia-smi --query-gpu=display_active`** —— 反正在每 2 秒那趟里顺手多拿一个字段，
   零额外开销的兜底判据（`Enabled` / `Disabled`）。

外加 `WM_DISPLAYCHANGE` + `GetSystemMetrics(SM_CMONITORS)` 处理**拔线**（单屏走 DPMS 不会触发，
换多屏/断链路时有用）。

实测延迟：关屏约 **2.7 秒**、开屏约 **0.2 秒**。通知只在状态真变时来，代码里另外做了去重
（开机/解锁会重复播 `1`）。

快速「关屏→开屏」时第二次 `Apply()` 可能撞上第一次还没下发完。直接 return 会让灯**永久停在熄灭状态**，
所以改成「记一个 `_applyPending` 待办，等这轮 `do/while` 结束再补一次」。

---

## 实现要点：无 UAC 弹窗的引导器

`launcher/Launcher.cs` —— 一个 WinExe（`asInvoker`，绝不分配控制台、绝不自己弹 UAC）的两段式引导：

```
非管理员分支：
  1. 把 HKCU\Software\Classes\ms-settings\Shell\Open\command 的 (default) 指向自身，
     并写一个空的 DelegateExecute 字符串值
  2. 拉起 %SystemRoot%\System32\fodhelper.exe
     —— 它在 Windows 的 autoElevate 白名单里，会以高完整性身份重新执行上面那条 command
  3. 睡 2500 ms（fodhelper 读注册表 + 拉起新实例需要时间，清太早会落空）
  4. 无条件 DeleteSubKeyTree 清掉 ms-settings 键，退出

管理员分支：
  · 先用 FindWindowW 找已有窗口，找到就 ShowWindow(9) + SetForegroundWindow 置前并退出（防多开）
  · 否则 Process.Start(FanHud.exe)，CreateNoWindow=true
    —— 父进程已是 High，子进程继承完整性，不进 UAC、不开控制台
```

配套还有一个 `Mutex(@"Local\FanHud.Launcher")`：连点两下不会并发写注册表。

> ⚠️ 这个手法借用了 Windows 自带的 autoElevate 程序，属于本机便利性考虑，
> **不是正规提权途径，微软随时可能修**。如果你不想要它，直接用 `out\FanHud.exe` 走正常 UAC 即可，
> 主程序完全不依赖引导器。也不要把引导器用在别人的机器上。

---

## 试过、确认不可用的路子

写在这里省得后来人重走一遍（2026-11 在本机逐条实测）：

| 路子 | 结论 |
| --- | --- |
| `\\.\LCD` + `GetDevicePowerState` | `CreateFile` 失败 `err=2`，本机没有该设备接口（笔记本才有） |
| DDC/CI 读 VCP `0xD6`(power) | 恒返回 `1`(On)，**关屏后仍是 1**，反映不了 DPMS |
| DDC/CI 可用性 | 屏一灭整条通道就断，`GetVCPFeatureAndVCPFeatureReply` 返回 `err=-1071241853` |
| `EnumDisplayDevices` / `SM_CMONITORS` | 关屏前后完全不变（只能判「插没插」，不能判「亮没亮」） |
| `nvidia-smi display_attached` | 恒 `Yes`，没意义；要看 `display_active` |
| 挂 WorkerW 壁纸层做挂件 | 挂上去就位于图标层之后、**收不到鼠标点击**，而本工具核心交互就是点按钮 |
| `ledMode` 2/3/5/6/7/10/22–32 | `AdvnacedSetMode4` 里是空 case，发了没反应 |

---

## 排错

| 现象 | 原因 | 处理 |
| --- | --- | --- |
| 标题显示「需管理员权限」 | 未提权 | 右键以管理员身份运行，或用 `FanHudLaunch.exe` |
| 标题显示「RGB 不可用」 | 已提权但 `bInit=false` | 看 `out\fanhud.log`，通常是 `SMBCtrl` 版本不匹配或 GCC 没装 |
| 日志里 `RGB_Motherboard 类型未找到` | 找不到 `RgbMotherboard.dll` | 确认 GCC 装在 `C:\Program Files\GIGABYTE\Control Center`，或改 `RgbBackend.cs` 的 `GccDir` |
| 点按钮无反应 | GCC 托盘进程正占着通道 | 退出 GCC 再试 |
| 型号徽章为空 | 尚未初始化完成 | 等 1–2 秒（RGB 初始化在后台线程） |
| 数据行全是 `--` | 找不到 `nvidia-smi` | 确认 `%SystemRoot%\System32\nvidia-smi.exe` 存在；非 N 卡属正常 |
| 灯效下发成功但灯不变 | MCU 卡在旧状态 | 关掉 FanHud 重开（启动时会主动下发一次当前选择） |
| 编译报 `CS1617: 选项 "7.3" 无效` | 老编译器 | 设 `FANHUD_CSC_DIR` 指向新 Roslyn，见 [编译](#编译) |

日志位置：`out\fanhud.log`（主程序）与 `out\launcher.log`（引导器），都是追加写、UTF-8。

---

## 兼容性

程序不认型号白名单，它读的是主板控制器报上来的能力：

- `bInit` —— SMBCtrl 初始化是否成功（非管理员时必失败）
- `MB_Id` —— `UnknownMB` 直接判为不可用
- `LedCtrlBy` —— 决定 `Apply(3)` 走哪条分流；`Apply(12)` 要求 `bCtrlFromUsb=True`
- `lstLayout` —— 灯区数量与每区 `led_type`，`Apply(12)` 的实际循环依据

已在 **B760M GAMING X WIFI6E DDR4 GEN5** 验证：`IT5711` + `bCtrlFromUsb=True` + 4 区 `3,4,4,4`。

**别的板子要注意**：`ledType` 组合会变（常见 `4,4,4,4`、`3,3,3`、`1,4,4`），
`ApplyAllRainbow()` 里的映射表就是按 `ledType` 分支的，可能要给新板子补 case。
`Apply(12)` 在不支持 USB 通道的板子上会失败，得改走 `Apply(3)`。

---

## 文件清单

```
FanHud.csproj          MSBuild 项目（.NET Framework 4.8 / x64 / WinExe / LangVersion 7.3）
app.manifest           requireAdministrator 提权清单
FanHud.ico             图标（16–256 多尺寸 ICO）
App.xaml(.cs)          应用入口、单实例 Mutex、全局异常日志
MainWindow.xaml        界面（无边框、圆角、透明底，深色）
MainWindow.xaml.cs     界面逻辑、效果表、颜色表、防抖下发、nvidia-smi 采样
RgbBackend.cs          技嘉 RGB 反射后端（Init / ApplyPerZone / ApplyAllRainbow / SetWave）
DisplayWatcher.cs      显示器电源状态监听（关屏灭灯）
DesktopHost.cs         桌面挂件行为（不进任务栏/Alt+Tab、Win+D 后自动回来）
SingleInstance.cs      把已有窗口提到前台
launcher/              无 UAC 弹窗的引导器（独立 exe）
tools/make_icon.py     图标生成脚本（Pillow，可重新生成 FanHud.ico）
docs/                  截图与图标预览
build.cmd              一键编译两个 exe 到 out\
```

---

## 相关项目

同作者的其他离线小工具（纯单文件 HTML，浏览器直接跑）：

- [single-file-tools](https://github.com/lryxFantasy/single-file-tools) —— 入口页

---

## 许可

MIT。见 [LICENSE](LICENSE)。

技嘉的 DLL（`RgbMotherboard.dll` / `RgbCommon.dll` / `GBT_Comm_Fun.dll` / `RGBFI.dll` /
`MB.CPNT.dll`）**不在本仓库内**，版权归 GIGABYTE 所有，本项目只是在运行时从用户自己装的
GCC 目录里加载它们。本仓库不含任何 GIGABYTE 反编译代码，只有公开的 COM/反射调用面。

本项目与 GIGABYTE 官方无关，未获其背书。**用它改主板灯效，风险自负**——直接写 SMBus/IO 端口
在极端情况下可能让控制器进入异常状态，重装 GCC 或主板断电放节能恢复。
