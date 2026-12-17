# ClassManageServies · 课堂管理控制台

基于 **.NET 10 + WPF 原生界面** 的 Windows 桌面后台程序。首次运行静默驻留系统托盘，主界面为原生 WPF 窗口（不再内嵌浏览器内核），具备截屏留证、摄像头拍照、全量进程时间线、自习课摄像头录制（实时画面预览 / 10 分钟分段 / 拼接 / 提取音轨 / 音量统计）、受保护进程、ZIP 导出等能力。

> ⚠️ **合规与授权**：本程序包含屏幕抓拍、摄像头拍照、麦克风录制与进程管控能力。请仅在你拥有管理权限、且已向被管理对象明示并取得同意的环境（如学校机房、自有设备）中部署使用。

---

## 一、功能清单

| 模块 | 说明 |
|---|---|
| **单实例运行** | 已有实例在运行时，再次启动会把已有实例主窗口唤到前台后自身退出（Mutex + 命名管道 IPC） |
| **静默启动** | 首次启动不弹窗，仅托盘图标；双击托盘或菜单"打开主窗口"显示界面 |
| **定时截屏** | 默认每 5 分钟抓拍一次屏幕（DPI 感知，物理像素采集） |
| **界面变化截屏** | 前台窗口句柄/标题/进程变化时抓拍，1.5s 去抖 + 20s 最小间隔节流 |
| **摄像头拍照** | 每次抓拍同步拍照，按次打开、拍完立即释放设备；失败 30s 内不重试 |
| **全量进程时间线** | 每秒扫描系统全部进程，记录每个进程的启动 / 退出 / PID 复用；JSONL 追加写盘、自动轮转，内存保留最近 5000 条 |
| **受保护进程** | 可配置受保护进程，被结束后自动拉起（5 秒节流）；**进程记录常驻，不提供关闭入口** |
| **三重防退出** | ① 关闭按钮仅隐藏到托盘；② 退出程序需管理口令；③ 独立 watchdog 进程，主进程被强杀后自动重启（正常退出有信号通知，不会被误拉起） |
| **自习课监控** | 临时口令开启/关闭（PBKDF2-SHA256 加盐，不存明文）；摄像头画面 + 麦克风录制（支持多摄像头切换）；录制中实时预览摄像头画面；每 10 分钟分段存为 MP4；停止后后台无损拼接 `merged.mp4`、提取音轨 `audio.m4a`、按 dB 阈值统计音量超限次数/峰值/平均值 |
| **最大化预览窗口** | 录制中点击"放大预览"打开全屏最大化窗口：大画面实时预览 + 右侧实时分贝（麦克风 RMS、电平条、阈值标记、峰值）、录制时长/分段信息；关闭预览不影响录制 |
| **设置页** | 左下角入口：录制帧率（15/24/30）、录制分辨率（原始 / 1920×1080 / 1600×900 / 1280×720，按比例缩放补边）、预览帧率、摄像头选择与检测、启动后自动运行的程序路径，修改自动保存 |
| **数据查看** | 浏览人物分析归档的图片与视频片段（缩略图、打开/定位），查看桌面快捷方式新增/移除记录 |
| **桌面快捷方式监控** | 每 20 秒检查当前用户桌面与公共桌面的快捷方式（`.lnk`/`.url`）新增与移除，记录名称、时间与目标路径到 `rec/shortcuts.jsonl` |
| **随机点名** | 倒计时 3 秒（期间实时显示摄像头画面）→ 1920×1080 摄像头拍照 → NanoDet-Plus 检测画面中的人物身体 → 随机抽取一位 → 裁剪并高质量放大显示该同学局部画面，右侧显示带选中框的现场照片；照片与局部图保存到 `rec/rollcall/` |
| **U 盘插入提示** | 监听 `WM_DEVICECHANGE`（隐藏顶层窗口，无 WMI/无轮询）；插入可移动磁盘时在屏幕右下角弹出提示，显示盘符/卷标/容量，带「打开 U 盘」「关闭」按钮；强置顶（每 80ms 重新声明 `WS_EX_TOPMOST` 与 `SetWindowPos(HWND_TOPMOST)`，压过希沃管家等置顶弹窗），30 秒自动关闭 |
| **ZIP 导出** | 流式打包抓拍、照片、时间线、录制视频与音轨、会话统计、配置（媒体直接存储不压缩） |

---

## 二、界面（WPF 原生）

层级沿用原来的四个页面与侧栏分组（监控 / 数据），控件参考 BiliDesk 的 Fluent 做法：自绘标题栏 + 细边框卡片 + 圆角导航 + 矢量线性图标（`Controls/Icon.cs` 绘制，不依赖字体图标或图片）+ 原生列表虚拟化。

- **运行总览**：四格指标条 + 最近进程记录（带彩色首字母图标）+ 运行状态
- **自习课监控**：录制控制条、参数条、**人物分析开关（默认关闭）**、**实时画面面板**（录制中按 `PreviewFps` 帧率显示正在录制的摄像头画面，默认 20 帧/秒，旁边显示录制时长、当前分段与进度、已完成分段数；录制中可点"放大预览"打开最大化预览窗口）、录制会话表（时长、状态、分段数、音量超限次数与峰值、文件、打开目录）
- **进程记录**：全部进程事件（时间/图标/进程名/PID/事件/受保护标记，类型筛选 + 进程名或 PID 搜索，最多 2000 条虚拟化列表）、受保护进程设置
- **抓拍记录**：抓拍/拍照留证记录，双击可定位文件
- **数据查看**：人物归档图片/视频（缩略图 + 打开/定位）与桌面快捷方式变化记录
- **设置**（侧栏左下角）：录制帧率/分辨率、预览帧率、摄像头选择与检测、数据目录更改、启动后自动运行的程序、打开数据目录
- **随机点名**：独立页面；点击「开始点名」后画面中央显示 3-2-1 倒计时并实时显示摄像头画面，自动拍照识别画面中的人物并随机抽取一位，左侧大图放大显示抽中人物的局部裁剪，右侧显示带蓝色选中框的现场照片；可一键打开照片目录
- **U 盘插入提示**：右下角置顶弹窗（`UsbToastWindow`），不抢焦点、不出现在任务栏/Alt+Tab；鼠标悬停时暂停自动关闭

界面文件位于 `src/ClassManageServies/Views/`、`Themes/`、`Controls/`、`ViewModels/`。

---

## 三、目录结构

```
ClassManageServies/
├── ClassManageServies.sln
├── README.md
├── publish.bat                       # 一键发布脚本（独立 + R2R + 文件夹形式）
├── ClassManageServies_win_x64_full.zip   # 已打包的完整发布包（含 ffmpeg）
├── docs/
│   ├── PROMPTS.md                    # "大厂风格 / 去 AI 味"提示词合集
│   ├── ARCHITECTURE.md               # 架构与数据流
│   └── TECH_STACK.md                 # 技术栈说明与复用指南（供其他项目参考）
├── tools/ffmpeg.exe                  # win-x64 静态构建（gdigrab/dshow/libx264/aac）
└── src/ClassManageServies/
    ├── Program.cs                    # 入口：单实例 / watchdog / 全局异常日志
    ├── App.cs                        # WPF Application：合并主题资源、启动服务
    ├── AppHost.cs                    # 协调服务、静默驻托盘、退出保护、UI 线程调度
    ├── config.json
    ├── Models/Models.cs
    ├── Infrastructure/               # 配置、路径、单实例+IPC、原子 JSON 存储
    ├── Native/                       # Win32 API（前台窗口/进程/拖拽）+ DWM 圆角
    ├── Controls/Icon.cs              # 矢量线性图标控件
    ├── Themes/                       # Tokens / Icons / Styles 资源字典
    ├── ViewModels/Rows.cs            # 列表行模型
    ├── Views/
    │   ├── MainWindow.xaml           # 自绘标题栏 + 侧栏 + 页面宿主 + 轻提示
    │   ├── RecordingPreviewWindow    # 录制最大化预览窗口（大画面 + 实时分贝）
    │   ├── PasswordDialog / ExitDialog
    │   └── Pages/                    # 总览 / 自习课监控 / 随机点名 / 进程记录 / 抓拍记录 / 数据查看 / 设置
    ├── Services/                     # Capture / Camera / ProcessTimeline / StudyRecording / FfmpegTools / UsbWatch
    │                                 # PasswordGate / ZipExport / ScreenPreview / PersonDetector /
    │                                 # PersonAnalysis / AudioLevel / DesktopShortcut
    ├── Guard/Watchdog.cs             # 独立守护进程 + 正常退出信号
    └── Tray/                         # 托盘图标与菜单
```

---

## 四、编译与发布

### 环境要求
- Windows 10/11 x64（也可在 Linux 上交叉编译，需 `EnableWindowsTargeting`，项目已配置）
- **.NET 10 SDK**
- 目标平台固定 x64

### 发布（已实测）

交付的 **`ClassManageServies_win_x64_full.zip`** 即发布产物，解压即用。重新生成可双击 `publish.bat`，或命令行：

```bash
cd src/ClassManageServies
dotnet publish -c Release -r win-x64 --self-contained true \
  -p:PublishReadyToRun=true -p:PublishSingleFile=false \
  -p:PublishTrimmed=false -o ../../publish
```

| 配置项 | 值 | 作用 |
|---|---|---|
| `SelfContained` | true | 自带 .NET 运行时，目标机无需安装 .NET |
| `PublishReadyToRun` | true | 预编译为本机代码，启动更快 |
| `PublishSingleFile` | false | 文件夹发布 |
| `PublishTrimmed` | false | WPF/反射依赖，禁止裁剪 |

发布产物：

```
publish/
├── ClassManageServies.exe        主程序（WPF 原生界面，独立 + R2R）
├── *.dll                         .NET 运行时 + WPF + OpenCvSharp
├── config.json
├── tools\ffmpeg.exe              摄像头/麦克风录制用（发布包已内置；Git 仓库因单文件 >100MB 未收录）
└── tools\models\nanodet.onnx     人物检测模型（NanoDet-Plus 416，3.7MB）
```

> 部署：整体解压 `publish\` 到目标机器，**以管理员权限**运行 `ClassManageServies.exe`。
> 首次运行无窗口，托盘出现图标；双击打开主界面。
> 退出：托盘右键 → "退出程序…" → 输入 `%LOCALAPPDATA%\ClassManageServies\.exitkey` 中的口令。

### 调试运行
VS 打开 `ClassManageServies.sln` 按 F5，或 `dotnet run -c Debug`。

---

## 五、自习课录制流程

1. 点击"开启录制"，设置 4–64 位临时口令（PBKDF2-SHA256，随机盐，不落明文）。
2. ffmpeg 以 `gdigrab` 抓屏、`dshow` 抓麦克风（设备名自动枚举，首个音频输入；也可在 `config.json` 指定 `Study.AudioDevice`）。
3. 录制期间"实时画面"面板按 `Study.PreviewFps`（默认 20，范围 1–30）以 640px 宽度缩放抓取屏幕预览：后台线程 GDI 抓帧到复用字节缓冲，回到 UI 线程写入复用的 WriteableBitmap（避免跨线程写位图导致预览空白），页面不可见时自动跳过，同时显示录制时长、当前分段、本段进度与已完成分段数。录制中可点击"放大预览"打开最大化窗口（大画面预览 + 实时分贝）；最大化窗口打开期间主界面预览自动暂停抓取。
   实时分贝通过 NAudio `WaveInEvent` 读取默认麦克风（16kHz 单声道）计算 RMS dBFS，显示当前值、电平条、阈值标记与峰值，仅预览窗口打开期间运行，关闭窗口或停止录制即释放设备。
4. 用 `-f segment` 每 **10 分钟**切一段：`rec\recordings\<会话ID>\seg_000.mp4, seg_001.mp4 …`，关键帧对齐分段点。
5. 点击"停止录制"并输入正确口令后，后台依次执行：
   - **无损拼接**：`concat` demuxer + `-c copy` 生成 `merged.mp4`（失败时自动回退为重编码）；
   - **提取音轨**：`-vn -c:a copy` 生成 `audio.m4a`（回退 AAC 转码）；
   - **音量分析**：按 1 秒帧计算单声道 16 kHz RMS，`RMS > AudioThresholdDb` 记为一次超限，统计**超限次数、峰值 dB、平均 dB、超限时间点**；
   - 默认拼接成功后清理分段（`Study.KeepSegments=true` 可保留）。
6. 结果写入 `study-sessions.json` 及会话目录 `session.json`，界面会话表可查看并一键打开目录。
7. **人物分析（`Study.PersonAnalysis`，默认关闭）**：开启后仅在自习录制中按 `PersonSampleSeconds`（默认 5 秒）低频抓屏，用 NanoDet-Plus 416（COCO `person` 类，检测人物身体，不依赖人脸清晰度）做 CPU 推理（模型 3.7MB，单线程约 12ms/帧，比旧 YOLO11n 快约 6 倍）；命中时保存标注图到 `rec/person/recording/<会话ID>/images/` 并记录时间段，录制拼接完成后用 ffmpeg 把对应片段裁剪到 `rec/person/recording/<会话ID>/clips/`。空闲（未录制）时逐个分析摄像头抓拍照片，命中人物的标注图归档到 `rec/person/camera/`。关闭时不加载模型、不启动分析线程，零额外开销。

若 ffmpeg 缺失或损坏，仅录制功能不可用，并给出明确提示；ffmpeg 异常退出时已录分段会自动尝试收尾。

---

## 六、配置速查（config.json）

| 项 | 默认 | 说明 |
|---|---|---|
| `Capture.IntervalMinutes` | 5 | 定时抓拍间隔（分钟） |
| `Capture.CaptureOnForegroundChange` | true | 界面变化时抓拍 |
| `Capture.MinIntervalSeconds` | 20 | 两次抓拍最小间隔（性能节流） |
| `Capture.JpegQuality` | 82 | 截图 JPEG 质量 |
| `Capture.CameraIndex` | 0 | 摄像头序号 |
| `ProcessMonitor.PollIntervalMs` | 1000 | 全量进程扫描间隔（最小 500ms） |
| `ProcessMonitor.RecordExistingOnStart` | false | 启动时是否把已运行进程补记为启动事件 |
| `ProcessMonitor.AutoRestartProtected` | true | 受保护进程自动拉起 |
| `ProcessMonitor.ProtectRestartThrottleSeconds` | 5 | 同名进程拉起节流 |
| `Guard.WatchdogEnabled` | true | 独立守护进程 |
| `Guard.PreventExitWithoutPassword` | true | 退出需口令 |
| `Study.FfmpegPath` | tools/ffmpeg.exe | ffmpeg 路径 |
| `Study.OutputFps` | 30 | 录制帧率（5–30） |
| `Study.OutputWidth` / `Study.OutputHeight` | 0 / 0 | 录制输出分辨率；0 表示跟随摄像头原始分辨率，否则按比例缩放并补黑边 |
| `Study.PreviewFps` | 20 | 界面"实时画面"监看帧率（1–30），仅影响预览流畅度，不影响录制 |
| `General.AutoStartProgram` | false | 启动后是否自动运行指定程序 |
| `General.StartProgramPath` | "" | 启动后自动运行的程序路径 |
| `Study.SegmentMinutes` | 10 | 分段时长（分钟） |
| `Study.AudioThresholdDb` | -40 | 音量超限阈值（dBFS） |
| `Study.ExtractAudio` / `AnalyzeAudio` | true | 提取音轨 / 音量分析 |
| `Study.KeepSegments` | false | 拼接成功后保留分段 |
| `Study.AudioDevice` | "" | dshow 音频设备名，留空自动枚举 |
| `Study.PasswordMinLength` | 4 | 口令最小长度 |
| `Study.PersonAnalysis` | false | 人物分析开关，默认关闭；开启后录制中低频率采样检测人物身体 |
| `Study.PersonModelPath` | tools/models/nanodet.onnx | 人物检测模型路径（NanoDet-Plus 416 ONNX） |
| `Study.PersonSampleSeconds` | 5 | 录制中人物检测采样间隔（秒） |
| `Study.PersonConfidence` | 0.45 | 人物置信度阈值 |
| `Study.PersonThreads` | 1 | 推理线程数（低开销） |
| `Study.PersonIdleScan` | true | 空闲时分析摄像头抓拍照片 |

数据根目录默认使用**程序所在目录（根目录）**，可在设置页更改（冰点还原环境建议改到 D 盘等非还原分区，重启生效）：
`rec/`（所有产生的图片、音频、视频与人物归档：`rec/captures/screens`、`rec/captures/camera`、`rec/recordings/<会话ID>/`、`rec/person/{recording,camera}`、`rec/shortcuts.jsonl` 桌面快捷方式变化记录）、`exports/`、`timeline.jsonl`（超 64MB 轮转为 `timeline.old.jsonl`）、`process-rules.json`、`study-sessions.json`、`logs/`。

---

## 七、稳定性 / 性能 / 安全设计

- **性能**：WPF 原生渲染替代内嵌 Chromium，冷启动与内存占用大幅下降；列表使用虚拟化（`VirtualizingStackPanel` + 回收模式），界面线程每秒只做增量刷新；截屏、摄像头、进程扫描、ffmpeg 与预览抓取全在后台线程；实时预览仅在录制中且页面可见时运行（默认 20 帧/秒，复用位图缓冲无每帧分配）；进程时间线每秒一次全量快照、事件批量 2 秒落盘；ZIP 导出流式写入且媒体不压缩。
- **稳定性**：JSON 原子写入；时间线损坏行自动跳过；ffmpeg 所有调用带超时并杀死超时进程；录制中途异常退出自动收尾；全局异常写 `logs/error.log`；停止录制与开启录制在后台线程执行避免界面卡顿；时间线实时事件与加载数据按事件 ID 去重。
- **安全**：口令 PBKDF2-SHA256（10 万次迭代、随机盐、固定时间比较）；会话目录 ID 正则校验防路径穿越；规则名过滤非法字符并校验长度；退出需管理口令；ZIP 仅打包自身数据目录。

---

## 八、界面设计说明

原 HTML 原型已随 CefSharp 一并移除（`web/`、`prototype/` 不再使用）。设计语言保留白色桌面工具风格：13px 系统字体、细边框、4–8px 圆角、单一蓝色强调色，无渐变/无 Emoji/无装饰性大块阴影；控件模板集中在 `Themes/Styles.xaml`，配色集中在 `Themes/Tokens.xaml`。
