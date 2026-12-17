# 技术栈说明与复用指南

> 本文把 ClassManageServies 用到的技术栈、选型理由、关键实现和踩坑经验整理成一份可独立阅读的文档，目的是让**其他项目可以直接照搬**其中的方案（单实例、托盘常驻、WPF 高性能界面、录屏录音、人物检测、守护进程、独立发布等）。
>
> 与本文配套的还有：[README.md](../README.md)（功能与配置）、[ARCHITECTURE.md](ARCHITECTURE.md)（本项目的进程/线程/数据流）、[PROMPTS.md](PROMPTS.md)（界面风格提示词）。

---

## 一、技术栈总览

| 层次 | 技术 | 版本 | 选型理由 / 备注 |
|---|---|---|---|
| 运行时 | **.NET** | 10.0（`net10.0-windows`） | 当前主版本；WPF 原生桌面，性能与内存远优于内嵌浏览器方案 |
| 界面 | **WPF（XAML）** | .NET 自带 | 原生渲染、列表虚拟化、分辨率无关；`UseWPF=true` |
| 托盘 | **WinForms NotifyIcon** | .NET 自带 | WPF 无原生托盘控件，仅用 WinForms 的 `NotifyIcon`；`UseWindowsForms=true` |
| 语言 | C# | latest | `Nullable=enable`、`ImplicitUsings=enable` |
| 目标平台 | Windows x64 | `RuntimeIdentifier=win-x64` | 固定 x64，依赖原生 DLL 均为 x64 |
| 图像抓屏 | **System.Drawing.Common + GDI/GDI+** | 10.0.0 | `CopyFromScreen` 抓屏、`StretchBlt` 直接缩放，无整屏位图分配 |
| 摄像头 | **OpenCvSharp4** | 4.10.0.20241108 | `VideoCapture` 走 DirectShow（DSHOW），拍完即释放 |
| 录屏录音 | **ffmpeg** | 静态构建 win-x64 | `gdigrab` 抓屏 + `dshow` 抓麦克风 + `libx264`/`aac`，随包分发 |
| 人物检测 | **Microsoft.ML.OnnxRuntime + YOLO11n ONNX** | ORT 1.32.0 / yolo11n | CPU 推理、只取 COCO `person` 类；模型 11MB，懒加载 |
| 口令保护 | **PBKDF2-SHA256**（`Rfc2898DeriveBytes`） | .NET 自带 | 10 万次迭代 + 随机盐 + 固定时间比较，不存明文 |
| 进程管控 | `System.Diagnostics.Process` | .NET 自带 | 每秒全量快照做差分，记录启动/退出/PID 复用 |
| 持久化 | JSON（`System.Text.Json`）+ JSONL | .NET 自带 | JSON 原子替换写；时间线用 JSONL 追加写 + 轮转 |
| 打包导出 | `System.IO.Compression.ZipArchive` | .NET 自带 | 流式写 ZIP，媒体文件 Level 0 不压缩 |
| 单实例/IPC | `Mutex` + `NamedPipeServerStream` | .NET 自带 | 命名管道发 `OPEN` 唤醒已有实例 |
| 守护进程 | 独立进程 + `EventWaitHandle` | .NET 自带 | watchdog 防强杀，具名事件区分正常退出 |

> **没有引入**：CEF/Chromium、Electron、第三方 UI 库、Python 运行时。整个程序是自包含的单一 .NET 进程（外加一个 watchdog 子进程与 ffmpeg 工具进程）。

---

## 二、可直接复用的关键方案

下面每一节都给出「要点 + 关键代码/配置 + 适用场景」，可平移到其他项目。

### 1. WPF + WinForms 混用（只借托盘）

WPF 项目里用 WinForms 的 `NotifyIcon`，需要在 csproj 同时开启两个开关，并消除隐式 using 歧义：

```xml
<PropertyGroup>
  <UseWPF>true</UseWPF>
  <UseWindowsForms>true</UseWindowsForms>
</PropertyGroup>
<ItemGroup>
  <!-- 同时启用时，移除 WinForms 隐式 using，避免 Application/Control 等类型歧义 -->
  <Using Remove="System.Drawing" />
  <Using Remove="System.Windows.Forms" />
  <Using Include="System.IO" />
</ItemGroup>
```

**坑**：
- `Application`、`Control`、`Point`、`Size`、`Color` 等类型会歧义，用全名或别名（`using WinForms = System.Windows.Forms;`）。
- 托盘事件在**非 UI 线程**触发，回 UI 必须走 Dispatcher（见第 5 节）。
- `NoWarn` 加 `WFO0003`（WinForms/WPF 互操作告警）。

### 2. 单实例 + 唤醒已有窗口（Mutex + 命名管道）

方案：启动时抢一个全局 `Mutex`；抢到的是主实例，抢不到的是"第二次启动"，通过命名管道把 `OPEN` 发给主实例后自行退出。

```csharp
// 主实例
using var mutex = new Mutex(true, @"Global\ClassManageServies_SingleInstance", out var createdNew);
if (!createdNew)
{
    // 已有实例：发消息唤醒
    using var client = new NamedPipeClientStream(".", "ClassManageServies_IPC", PipeDirection.Out);
    client.Connect(1500);
    using var w = new StreamWriter(client);
    await w.WriteLineAsync("OPEN");
    return; // 当前进程退出
}
// 主实例：起 NamedPipeServerStream 循环监听 OPEN 消息 → Dispatcher 打开主窗口
```

**要点**：
- 用 `Global\` 前缀覆盖多会话；普通用户无权限建 Global 对象时回退到 `Local\`。
- 命名管道名与 Mutex 名保持一致且唯一。
- 收到 `OPEN` 后走 UI 线程调 `ShowMainWindow()`（含 Restore/Activate/Topmost 闪一下强置前）。

### 3. 静默启动 + 三重防退出

- **静默启动**：`App` 里不 `Show()` 主窗口，只创建托盘图标；首次运行弹一次气泡提示。
- **关闭即隐藏**：窗口 `OnCloseClick` / `Closing` 事件里 `Hide()`，不退出进程。
- **退出需口令**：退出口令散列写进隐藏文件 `.exitkey`（`Rfc2898DeriveBytes` 或简化为随机串），退出时弹框校验。
- **watchdog 防强杀**：主进程拉起一个带参数（`--watchdog=<pid> --shutdown-event=<name>`）的自身副本，定期 `WaitForSingleObject` 监视父进程；父进程消失且未收到"正常退出"信号则重新拉起。正常退出时主进程 `Set()` 具名 `EventWaitHandle`，watchdog 收到后自行退出，避免误拉起。

```csharp
// 正常退出通知
shutdownEvent.Set();  // watchdog 收到 → 不重启
```

### 4. 自绘无边框窗口 + 高性能界面（BiliDesk/Fluent 风格）

- `WindowStyle=None` + `WindowChrome` 自绘标题栏：`CaptionHeight=0`、`UseAeroCaptionButtons=False`，自己放最小化/关闭按钮。
- 圆角/阴影/最大化不盖任务栏：用 DWM/P/Invoke 处理（见 `Native/DwmInterop.cs`、`WindowMaximizeFix.cs`）。
- **矢量图标**：自定义 `Controls/Icon.cs` 继承 `Control`，用 `StreamGeometry` + `Pen` 描边绘制 24×24 线性图标，前景色继承 `Foreground`，不依赖字体图标或图片资源。
- **列表虚拟化**：`VirtualizingStackPanel` + `VirtualizationMode="Recycling"`， thousands 级列表也不卡。
- **低开销刷新**：主窗口一个 `DispatcherTimer`（1 秒）驱动当前页 `IPage.OnTick()`；后台事件写加锁队列，UI 节拍时批量合并到 `ObservableCollection`，按事件 ID/抓拍 ID 去重，避免逐条 UI 更新。
- **实时画面预览（本项目重点优化）**：复用一块 `WriteableBitmap` + GDI `StretchBlt` + `Marshal.Copy` + `WritePixels`，每帧零分配；帧率由配置控制（`PreviewFps`，默认 20），页面不可见时跳过。

```csharp
// 复用位图 + GDI 直接缩放（核心）
target.WritePixels(new Int32Rect(0, 0, w, h), buffer, stride, 0); // buffer 复用，无每帧 new BitmapSource
```

> 经验：界面"卡"通常不是机器性能问题，而是**每帧分配位图触发 GC** 或 **后台逐条刷新 UI**。把这两点改掉，即使核显 + 8G 的机器也能流畅。

### 5. Dispatcher 线程调度（后台 → UI）

统一封装，所有后台回调都经它回 UI：

```csharp
public void PostToUi(Action action)
{
    var d = Application.Current?.Dispatcher;
    if (d is null || d.CheckAccess()) { action(); return; }
    try { d.BeginInvoke(action); } catch { /* 关闭过程中忽略 */ }
}
```

### 6. 抓屏 + 摄像头拍照

- 抓屏：`System.Drawing` 的 `Graphics.CopyFromScreen`，注意 DPI 感知（manifest 里 `PerMonitorV2` + `longPathAware`）。
- 缩放：`Graphics.GetHdc()` + GDI `StretchBlt`（`SetStretchBltMode` 用 `COLORONCOLOR`）直接从屏幕 DC 缩放到目标尺寸，避免先分配整屏位图。
- 摄像头：OpenCvSharp `VideoCapture(index, VideoCaptureAPIs.DSHOW)`，**每次拍照打开→抓帧→立即 Release/Dispose**，不长期占用；失败后 30 秒内不重试。
- 前台窗口变化：`GetForegroundWindow` + 标题/进程名做 key，去抖（1.5s）+ 最小间隔（20s）节流。

### 7. ffmpeg 录屏录音 + 分段 + 拼接 + 音轨分析

命令骨架（参数用 `ProcessStartInfo.ArgumentList` 逐项加，避免转义问题）：

```bash
# 分段录制：gdigrab 抓屏 + dshow 抓麦克风，每 600s 一段，强制关键帧对齐
ffmpeg -f gdigrab -framerate 30 -draw_mouse 1 -i desktop \
       -f dshow -i audio=<设备名> \
       -c:v libx264 -preset veryfast -crf 26 -pix_fmt yuv420p \
       -force_key_frames "expr:gte(t,n_forced*600)" \
       -f segment -segment_format mp4 -segment_time 600 -reset_timestamps 1 \
       seg_%03d.mp4

# 无损拼接（失败回退重编码）
ffmpeg -f concat -safe 0 -i concat.txt -c copy -movflags +faststart merged.mp4

# 提取音轨
ffmpeg -i merged.mp4 -vn -c:a copy audio.m4a

# 音量分析：astats 输出 RMS，1 秒一帧
ffmpeg -i audio.m4a -vn -af "aresample=16000,aformat=channel_layouts=mono,asetnsamples=n=16000,astats=metadata=1:reset=1,ametadata=print:key=lavfi.astats.Overall.RMS_level:file=-" -f null -
```

**要点**：
- 音频设备名自动枚举：`ffmpeg -list_devices true -f dshow -i dummy`，正则抓 `"xxx" (audio)`。
- ffmpeg 调用统一带**超时保护**（`WaitForExit(timeout)` 超时 Kill），stderr 写日志并留尾。
- 分段拼接用 `-c copy` 快，失败（编码参数不一致）自动回退重编码。
- 优雅停止：向 ffmpeg stdin 写 `q` 让其封装最后一段，等待 6 秒后再强杀。

### 8. 人物检测（ONNX Runtime + YOLO11n，可平移到其他项目）

**适用场景**：需要在 CPU 上低成本检测"画面里有没有人/有几个人"，不要求识别身份、不依赖人脸清晰度。

- 模型：`yolo11n.onnx`（Ultralytics 官方 assets，约 11MB），输入动态 `[batch,3,h,w]`，输出 `[1,84,8400]`（4 个框参数 + 80 类分数）。
- 推理：ORT `InferenceSession`，`IntraOpNumThreads=1~2`、`ORT_SEQUENTIAL`，**懒加载**（用到才建 session），关闭时零开销。
- 预处理：letterbox 到 640×640（缩放 + 填 114 灰）→ BGR 转 RGB → `/255` → HWC 转 CHW → `DenseTensor<float>`。
- 后处理：只取 `person` 类（COCO 第 0 类，对应输出通道 4），阈值过滤 + NMS（IoU 0.45）。

```csharp
// 输出解析：person 分数在通道 4
var score = buffer[4 * anchors + i];
if (score < conf) continue;
var cx = buffer[i], cy = buffer[anchors + i];
var bw = buffer[2 * anchors + i], bh = buffer[3 * anchors + i];
// letterbox 逆变换回原图坐标 → 边界框 → NMS
```

**性能经验**：i7-9700 核显 8G 机器上，单帧 640 推理约几十~百毫秒；配合"录制中每 5 秒采样一次 + 空闲时每 5 秒处理一张"的低频策略，几乎不影响主程序。

### 9. 数据持久化（崩溃安全）

- **索引类小 JSON**（抓拍索引、会话列表）：先写临时文件再 `File.Move(tmp, path, overwrite:true)` 原子替换，避免写一半崩溃留下损坏文件。
- **高频事件**（进程时间线）：JSONL 追加写，2 秒批量刷盘，超 64MB 轮转为 `.old`；读取时只读尾部。
- 内存保留最近 N 条（如 5000）供 UI 查询，磁盘保留全量。

### 10. 流式 ZIP 导出

`ZipArchive` 直接流式写，不落临时目录；媒体文件（jpg/mp4/m4a）用 `CompressionLevel.NoCompression`，JSON 用 `Fastest`；正在写入被占用的文件 try/catch 跳过。

### 11. 独立 + ReadyToRun 发布（重点，可复用）

csproj 的 Release 配置：

```xml
<PropertyGroup Condition="'$(Configuration)'=='Release'">
  <SelfContained>true</SelfContained>        <!-- 自带 .NET 运行时 -->
  <PublishReadyToRun>true</PublishReadyToRun><!-- 预编译本机码，启动更快 -->
  <PublishSingleFile>false</PublishSingleFile><!-- 文件夹形式，便于替换 ffmpeg/模型 -->
  <PublishTrimmed>false</PublishTrimmed>      <!-- WPF/反射依赖，禁止裁剪 -->
  <DebugType>none</DebugType>
</PropertyGroup>
<PropertyGroup>
  <EnableWindowsTargeting>true</EnableWindowsTargeting> <!-- 允许在 Linux/macOS 交叉编译 -->
</PropertyGroup>
```

发布命令：

```bash
dotnet publish -c Release -r win-x64 --self-contained true \
  -p:PublishReadyToRun=true -p:PublishSingleFile=false -p:PublishTrimmed=false \
  -o ./publish
find publish -name '*.pdb' -delete
zip -rq app_win_x64_full.zip publish
```

**要点 / 坑**：
- 自包含校验：`publish/` 里应有 `coreclr.dll`、`hostfxr.dll`、`System.Private.CoreLib.dll`，目标机无需装 .NET。
- readyToRun 交叉编译：Linux 上也能生成 win-x64 的 R2R 镜像，前提是 `EnableWindowsTargeting=true` + 指定 `-r win-x64`。
- **外部工具/模型随包**：用 csproj `<Content Include=...><Link>tools\xxx</Link><CopyToOutputDirectory>PreserveNewest</...>` 让 ffmpeg、ONNX 模型自动进发布目录；不要用脚本手工 copy（易漏）。
- OnnxRuntime NuGet 会把 `*.lib`（导入库，约 21MB，仅编译期用）也复制进发布目录，加一个 `AfterTargets="Publish"` 的 target 删掉：

```xml
<Target Name="RemoveOnnxRuntimeLibs" AfterTargets="Publish">
  <ItemGroup><_OnnxLibs Include="$(PublishDir)*.lib" /></ItemGroup>
  <Delete Files="@(_OnnxLibs)" />
</Target>
```

---

## 三、新项目落地清单（按序照做）

1. 建 `net10.0-windows` 项目，`UseWPF=true`、`UseWindowsForms=true`，按第 1 节消除 using 歧义。
2. 决定界面风格：用 `Themes/Tokens.xaml`（配色）+ `Styles.xaml`（控件模板）+ `Controls/Icon.cs`（矢量图标）三件套，可直接拷过去改色。
3. 需要常驻后台：加单实例（第 2 节）+ 托盘 + 防退出（第 3 节）+ watchdog。
4. 需要界面流畅：用 Dispatcher 节拍批量刷新（第 4、5 节）+ 列表虚拟化；预览用复用位图。
5. 需要抓屏/拍照：照第 6 节；注意 DPI manifest。
6. 需要录制：内置 ffmpeg，照第 7 节命令骨架。
7. 需要人物检测：照第 8 节，模型用 Content 带进包。
8. 需要持久化/导出：照第 9、10 节。
9. 发布：照第 11 节；用 `publish.bat` 一键化。
10. 部署：整体解压，**管理员权限**运行（抓屏/进程管控需要）；首次静默驻托盘。

---

## 四、兼容性 / 安全性 / 性能基线

| 维度 | 结论 |
|---|---|
| 操作系统 | Windows 10/11 x64；管理员权限运行 |
| 运行时 | 自包含，目标机无需 .NET；不依赖 Visual C++ 运行库（ffmpeg 静态链接） |
| 低配机器 | i7-9700 + UHD630 核显 + 8G：人物分析默认关；录制 30fps/预览 20fps 可调低 |
| 安全 | 口令 PBKDF2-SHA256 加盐、不存明文；会话 ID 正则校验防路径穿越；规则名过滤非法字符；ZIP 仅打包自身数据目录 |
| 稳定 | 全局异常写 `logs/error.log`；JSON 原子写；ffmpeg 超时与异常退出收尾；watchdog 防强杀 |
| 性能 | UI 每秒增量刷新；抓屏/摄像头/进程/ffmpeg/预览全在后台线程；媒体 ZIP 不压缩；检测低频采样 |

---

## 五、依赖版本速查（迁移时对齐）

```
.NET 10.0 (net10.0-windows, win-x64)
System.Drawing.Common            10.0.0
OpenCvSharp4                     4.10.0.20241108
OpenCvSharp4.Extensions          4.10.0.20241108
OpenCvSharp4.runtime.win         4.10.0.20241108
Microsoft.ML.OnnxRuntime         1.32.0
模型: yolo11n.onnx (Ultralytics v8.3.0 assets)
工具: ffmpeg 静态 win-x64 (gdigrab/dshow/libx264/aac)
```

> 迁移到更低版本 .NET（如 net8.0-windows）时：上述 NuGet 包均有兼容版本，主要改动是把 `TargetFramework`、SDK 与 `LangVersion` 对齐；`EnableWindowsTargeting` 与发布参数保持不变。
