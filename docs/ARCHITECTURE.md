# 架构与数据流

## 一、进程与线程模型

```
┌─────────────────────────────────────────────────────────────┐
│ 主进程 ClassManageServies.exe（WPF Dispatcher 线程）         │
│  ├─ SingleInstance (Mutex + NamedPipe IPC)                  │
│  ├─ App (Application)：合并主题资源，启动 AppHost            │
│  ├─ AppHost：静默驻托盘、主窗口生命周期、退出保护            │
│  │    ├─ TrayController (NotifyIcon，经 Dispatcher 调度)    │
│  │    ├─ CaptureService (定时/前台变化截屏 + 摄像头拍照)    │
│  │    ├─ ProcessTimelineService (全量进程扫描 + JSONL)      │
│  │    ├─ StudyRecordingService (分段录制 + 拼接 + 音轨分析) │
│  │    ├─ ZipExportService (流式 ZIP 导出)                   │
│  │    └─ MainWindow (WPF 原生界面)                          │
│  │         ├─ OverviewPage / StudyPage / ProcessPage /     │
│  │         │  CapturesPage / DataPage / SettingsPage        │
│  │         ├─ RecordingPreviewWindow（最大化预览 + 实时分贝）│
│  │         ├─ ScreenPreview（录制实时预览，默认 20 帧/秒）   │
│  │         ├─ AudioLevelService（NAudio 实时麦克风分贝）      │
│  │         ├─ UsbWatchService（WM_DEVICECHANGE 监听 U 盘插入）│
│  │         └─ UsbToastWindow（右下角强置顶 U 盘提示弹窗）      │
│  │         ├─ RollCallPage / RollCallService（随机点名）      │
│  │         └─ PersonDetector / PersonAnalysisService（人物身体检测/归档） │
│  │    └─ DesktopShortcutService（每 20 秒检查桌面快捷方式）  │
│  └─ Watchdog 子进程 (--watchdog=<pid> --shutdown-event=…)   │
└─────────────────────────────────────────────────────────────┘
```

- **单实例**：拿不到 Mutex 的进程通过命名管道发送 `OPEN`，已有实例经 Dispatcher 打开主窗口后，新进程退出。
- **防退出**：关闭按钮仅 `Hide()`；托盘退出需口令（`.exitkey`）；watchdog 监视主进程，主进程被强杀时重新拉起；正常退出会 `Set()` 具名事件，watchdog 收到后退出。
- **线程模型**：界面完全在 WPF Dispatcher 线程；截屏、摄像头、进程扫描、ffmpeg、ZIP 导出均在后台线程。`AppHost.PostToUi` 统一 `dispatcher.BeginInvoke`；后台事件通过加锁队列写入页面，由主窗口 1 秒节拍批量刷新到 `ObservableCollection`（按事件 ID / 抓拍 ID 去重）。
- **实时预览**：`StudyRecordingService` 录制中，`StudyPage` 以 `1000/Study.PreviewFps` 毫秒（默认 20fps）的 DispatcherTimer 触发；后台线程调用 `Study.CopyPreviewFrame` 复制录制服务保留的最新摄像头帧到复用字节缓冲，`await` 回到 UI 线程后再 `WriteableBitmap.WritePixels`（位图有线程亲和性，必须 UI 线程写，否则异常被吞导致预览空白）；首次按主屏比例创建 640px 宽位图并复用；页面不可见时自动跳过。最大化预览窗口 `RecordingPreviewWindow` 用同样机制显示摄像头帧，打开期间主界面预览暂停抓取；其右侧实时分贝由 `AudioLevelService`（NAudio WaveInEvent，16kHz 单声道）计算 RMS dBFS，窗口关闭即释放设备。

## 二、数据流

```
屏幕 ──CopyFromScreen──► captures/screens/yyyyMMdd/*.jpg ─┐
摄像头 ─OpenCV DSHOW──► captures/camera/*.jpg             ├─► captures/index.json (原子写)
前台窗口 (去抖 + 节流) ────────────────────────────────────┘

Process.GetProcesses() 每秒快照（PID + 进程名 + StartTime）
   └─ diff 出 Started/Stopped（含 PID 复用、受保护进程拉起）
        └─ 内存环形 5000 条 + timeline.jsonl 追加（2s 批刷，64MB 轮转）

自习录制：
  ffmpeg gdigrab + dshow → recordings/<id>/seg_%03d.mp4（每 10 分钟）
  停止（口令校验）→ 后台 Finalize：
     concat copy → merged.mp4
     -vn -c:a copy → audio.m4a
     astats RMS（1s/帧）→ 超阈值计次/峰值/均值/时间点
     → study-sessions.json + recordings/<id>/session.json
```

## 三、界面层结构

| 文件 | 作用 |
|---|---|
| `App.cs` | 合并 `Themes/*.xaml`，处理 Dispatcher 未捕获异常，创建并启动 `AppHost` |
| `AppHost.cs` | 服务组合根：托盘、单实例、主窗口显示/隐藏、退出验证、数据目录打开、ZIP 导出 |
| `Views/MainWindow.xaml` | 自绘标题栏（WindowChrome）+ 侧栏导航（RadioButton 样式）+ 页面宿主 + 轻提示；1 秒 DispatcherTimer 驱动当前页面 `OnTick()` |
| `Views/Pages/*` | 七个页面（`UserControl` + `IPage` 接口）：总览/自习/随机点名/进程/抓拍/数据查看/设置，通过 `AppHost` 访问服务 |
| `Views/Pages/RollCallPage.xaml` | 随机点名页：3 秒倒计时 → 摄像头拍照 → 人物检测 → 随机抽取 → 局部放大显示 + 带框现场照片 |
| `Views/UsbToastWindow.xaml` | U 盘插入提示弹窗：右下角定位、工具窗口、每 250ms 重新 `SetWindowPos(HWND_TOPMOST)` 强置顶 |
| `Views/RecordingPreviewWindow.xaml` | 录制中的最大化预览窗口：左侧大画面实时预览，右侧实时分贝（电平条 + 阈值标记 + 峰值）与录制信息 |
| `Themes/Tokens.xaml` | 颜色、画刷、字体 |
| `Themes/Icons.xaml` + `Controls/Icon.cs` | 24×24 线性几何图标，前景色继承并描边绘制 |
| `Themes/Styles.xaml` | 按钮、输入框、开关、导航、分段筛选、列表、细滚动条模板 |
| `ViewModels/Rows.cs` | 时间线 / 会话 / 抓拍 / 规则行模型与行颜色映射 |

## 四、存储结构

```
%LOCALAPPDATA%\ClassManageServies\
├── captures/
│   ├── screens/yyyyMMdd/scr_*.jpg
│   ├── camera/cam_*.jpg
│   └── index.json
├── recordings/<yyyyMMdd_HHmmss_xxxxxxxx>/
│   ├── seg_000.mp4 …        （录制中；成功后默认清理）
│   ├── merged.mp4           拼接视频
│   ├── audio.m4a            提取的音轨
│   ├── session.json         会话元数据与音量统计
│   └── ffmpeg.log
├── exports/ClassManage_export_*.zip
├── timeline.jsonl / timeline.old.jsonl
├── process-rules.json
├── study-sessions.json
├── logs/ (error.log)
└── .exitkey
```
