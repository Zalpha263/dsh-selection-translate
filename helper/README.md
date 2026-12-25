# DSH 划词翻译 · Windows 原生助手

自研 C# WPF 助手（.NET 10，`net10.0-windows`，WinExe，PerMonitorV2，无第三方 NuGet 包、无 Electron/Python、无全局键盘钩子）。它只通过由 DSH Host 启动时继承的私有 stdin/stdout 管道通信，不监听端口、不联网、不读取 DSH 凭据。

## 产物与部署

发布目录：`..\bin\win-x64\`。**整个目录需一起保留**（exe 已内含 .NET 运行时和托管程序集，旁边 5 个是 WPF 原生 DLL）：

| 文件 | 字节数 |
| --- | ---: |
| `DSHSelectionHelper.exe` | 57,924,986 |
| `D3DCompiler_47_cor3.dll` | 4,741,488 |
| `wpfgfx_cor3.dll` | 1,956,176 |
| `PresentationNative_cor3.dll` | 1,235,240 |
| `PenImc_cor3.dll` | 158,032 |
| `vcruntime140_cor3.dll` | 124,544 |
| **合计（6 文件）** | **66,140,466（63.08 MiB）** |

入口保持 `bin\win-x64\DSHSelectionHelper.exe`，目标机不需要安装 .NET。

> 单文件说明：曾发布并测试包含原生库自解包的单文件（61,645,357 字节），但 `IncludeNativeLibrariesForSelfExtract=true` 每次启动都要写 `%TEMP%\.net`。在本机由 Node `spawn` 时出现提取权限错误（bundle exit 2147516576 / code 5）。因此改用任务允许的同目录自包含文件夹方案：托管程序集仍打进 exe，5 个 WPF 原生 DLL 放在同目录，不再需要写 `%TEMP%` 或额外环境变量。

## 构建 / 发布

在 `helper\` 目录：

```powershell
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o ..\bin\win-x64
```

项目属性已包含 `SelfContained=true`、`PublishSingleFile=true`、`IncludeNativeLibrariesForSelfExtract=false`、`EnableCompressionInSingleFile=true`、`DebugType=embedded`。实测 Release 构建：**0 warning / 0 error**。

## 源码结构

- `DSHSelectionHelper.csproj`、`app.manifest`、`App.xaml(.cs)`：单项目入口、PerMonitorV2、启动/退出与全局异常兜底；缺少 token 环境变量时以退出码 2 直接退出。
- `Core/PipeClient.cs`、`HelperEnvironment.cs`、`AppController.cs`：私有 stdin/stdout 上的 NDJSON/UTF-8 协议、一次性令牌握手、设置/会话状态机、按钮/浮窗/错误提示编排。类名保留 `PipeClient` 以避免无意义重命名。
- `Native/MouseHook.cs`：独立消息泵线程上的 `WH_MOUSE_LL`。回调只做整数与时间计算、识别“翻译”按钮区域并吞掉其按下/抬起，然后投递到 UI Dispatcher；不在回调内做 UIA、剪贴板或进程枚举。
- `Native/WindowInspector.cs`、`Native/NativeMethods.cs`：Win32 目标窗口分类（自身/桌面/任务栏/壳层/非前台过滤）、终端识别、密码框样式探测及 P/Invoke。
- `Services/UiaTextReader.cs`、`SelectionCaptureService.cs`：统一取词管线；剪贴板未取到文字后回退 UIA（独立 MTA 任务 + 超时）。
- `Services/ClipboardSelectionReader.cs`、`ClipboardSnapshot.cs`、`ClipboardWriter.cs`：剪贴板快照/恢复、SendInput 复制（剪贴板主路径）、译文复制。
- `UI/TranslationWindow.xaml(.cs)`、`TranslateButtonWindow.xaml(.cs)`、`ErrorToastWindow.xaml(.cs)`、`Theme.cs`、`WindowPlacement.cs`：无边框圆角卡片与按钮、浅/深色主题、DPI/多显示器翻转与工作区约束。
- `tests/preview-*.png`：离屏 WPF 探针生成的浅/深主题及按钮/提示条预览，仅作设计留档。

## 行为要点

1. **手势与按钮**：左键按下到释放的位移超过系统拖拽阈值（至少 6 px），或在系统双击时间/矩形内完成双击、三击，才成为候选；释放点必须属于其他进程且非桌面/任务栏/壳层窗口、当前仍为前台，并通过 Win32 `ES_PASSWORD` 密码框预检。随后运行统一取词管线（见 2）；取到非空选区才显示按钮，空拖、滚轮或非文字拖动不显示。按钮窗口 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`，不抢焦点，并由卡片自身的 `MouseLeftButtonUp` 直接投递；滚轮、其它点击、焦点切换（140 ms 轮询前台）或禁用设置都会隐藏按钮并取消尚未完成的取词。取词结果只暂存在内存，不写日志、不向 Host 发送，直到点击翻译按钮。
2. **统一取词：剪贴板优先，UIA 兜底**：松手先等 45 ms 让目标窗口提交选区；快照剪贴板后 `SendInput Ctrl+C`（终端用 `Ctrl+Shift+C`），按剪贴板序列号变化读取 `CF_UNICODETEXT`；成功、空结果、超时和取消都恢复快照。剪贴板没有结果时才用 `AutomationElement.FromPoint` 向上找 `TextPattern.GetSelection`，再试 `FocusedElement`（硬超时 700 ms）。UIA 的超时或空结果只是本轮取词失败，不会阻断剪贴板路径，也不再按应用维护剪贴板名单（Steam、Edge PDF、Acrobat 等统一走同一管线）。
3. **快照与恢复**：`ClipboardSnapshot` 枚举全部格式，能安全备份的逐项保存（Unicode/ANSI、HTML/RTF/已注册 HGLOBAL、DIB/DIBv5、HDROP、Bitmap、Palette、Metafile）；无法备份的格式跳过并计数，其余照常快照/恢复（selection-hook 式尽力恢复）。只要曾注入复制键，清理/恢复就不受取消影响。恢复失败或跳过了格式时，即使取到文本也在浮窗顶部显示黄色提示；如果一个可备份格式都没有，则在改动剪贴板前取消。
4. **按钮点击与本地校验**：点击按钮时要求源窗口仍在前台，并直接使用这次手势缓存的文本（不再二次复制或 UIA），然后校验长度 `maxChars`（默认 6000，Host 下发限制在 1–200000）与 ASCII 英文字母；不合法时在释放点旁提示条显示简短中文错误（3.8 s），不向 Host 发 `translate`。
5. **浮窗**：同一时间仅一个 `TranslationWindow`（外层 408 DIP 宽；内容自适应高度，上限 520 DIP，超出后在正文/原文区域纵向滚动）。只读可选择纯文本 `TextBox`，不解析 Markdown/HTML，不显示推理。准备中/翻译中用中文状态与不确定进度线；`delta` 逐段追加，`done` 用完整文本替换；错误区中文可读，`retryable=true` 才启用重试。标题栏原生 `WM_NCLBUTTONDOWN/HTCAPTION` 拖动，不依赖 `Window.DragMove()`；窗口尺寸/DPI 改变时自动重算位置。工具栏提供“复制”（仅 `Clipboard.SetText(译文)`，带“已复制/复制失败”反馈）、“重试”（发 `retry`，保留原文/当前 id）、“关闭”（进行中发 `cancel` 再关窗）；“查看原文”折叠显示源文；`Esc`、Alt+F4 关闭也会走同一关闭逻辑。新翻译替换旧浮窗但不向旧 id 发 `cancel`，Host 旧会话保留，旧 id 的晚到消息全部忽略。
6. **协议**：启动后立即向 stdout 写首行 `hello`（含环境变量令牌）；Host 在私有 stdin/stdout 通道上验证后发 `settings`，更新 `enabled`/`maxChars`；`translate`/`retry`/`cancel` 的 id 是助手生成的 GUID `D` 格式；仅当 `id == 当前 id` 且当前请求仍在途才处理 `phase`/`delta`/`done`/`error`，未知 type、畸形行、错 id、终态后的重复消息都忽略。禁用时隐藏按钮/浮窗/提示条，若当前请求在途则发 `cancel`。`enabled` 默认 `true`，Host 初始 `settings` 是最终权威。stdin EOF/断开以退出码 0 结束；UI 卡死时有 2.4 s 看门狗强制退出；退出前等待正在进行的剪贴板恢复（最多约 1.1 s）。日志仅写 stderr 的操作状态/异常类型，不写源文、译文、token 或消息载荷。

## 已测与未测

**已在本机自动验证**

- `dotnet build -c Release`：0 warning / 0 error；`dotnet publish ... -o ..\bin\win-x64`：生成 6 个自包含文件，入口 exe 可启动。
- v0.1.3 统一取词重构：`dotnet run --project tests\SelectionPipelineChecks\SelectionPipelineChecks.csproj -c Release` 的 6 项排序检查通过（剪贴板成功不走 UIA、失败才兜底、取消/密码不进入 UIA 等）；Release 构建通过，仅 NuGet 在线漏洞源不可达的 NU1900 网络警告。
- 原生助手在改为私有 stdin/stdout 通道后重新发布；由主代理的 Node `HelperBridge` 实际拉起发布 exe，完成 `hello`（protocol=1、令牌）→ `settings` 握手并保持运行，管道/进程关闭后正常退出。子代理早先的命名管道冒烟只保留作历史记录，不再是当前传输方式。
- 离屏 WPF 探针（临时，已清理）覆盖：浅/深主题外框 408×520 上限与滚动到底、准备/流式/done/error/重试状态、`delta` 追加与 `done` 替换、按钮启用门控、复制/重试/关闭事件、未授权关闭被取消、Alt+F4 路径、原文折叠、按钮 90×46 外框与 74×30 命中区（本机 200% DPI）、提示条紧凑尺寸、锚点自动翻转/负坐标副屏/工作区夹取。

**尚未实际桌面验收（由主代理在真实 Host/桌面继续）**

- 真实鼠标拖选/双击/三击 → 按钮出现/消失与点击时源窗口保持前台、焦点不被按钮夺走的端到端测试；取词期间用户另点别处/切换前台/切换设置的行为。
- 各真实应用（记事本、浏览器、VS Code、Office、Windows Terminal/OpenConsole）上的 UIA 成功/超时/密码框过滤、实际 `Ctrl+C`/`Ctrl+Shift+C` 注入与剪贴板多格式备份恢复（Bitmap/Palette/Metafile/FileDrop/HTML/RTF）、剪贴板被占用/恢复失败提示；本地验证未改动系统剪贴板，避免干扰桌面。
- 实际多显示器不同 DPI 拖动与跨屏 DPI 变化。

**传输方式说明**：Windows 下 Node 创建的命名管道曾拒绝 .NET 10 客户端连接（`UnauthorizedAccessException`/error 5）。最终 Host 改为把助手作为子进程启动，经 stdio 私有匿名管道交换同样的 NDJSON 协议与一次性令牌握手；不依赖命名管道 ACL，不监听网络，不写 `%TEMP%`。主代理已在真实发布 exe 上验证通道握手。真实 DSH Host 中助手进程与设置页“运行中”状态也已验证，但系统级鼠标注入未获批准，因此真实拖选/点击链路仍需手动验收。
