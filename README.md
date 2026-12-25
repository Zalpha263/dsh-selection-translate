# dsh-selection-translate · DSH 划词翻译

在 Windows 桌面的任意可选文字应用中选中英文，松开鼠标后旁边会出现“翻译”按钮。点击后，使用 DSH 的模型在独立置顶浮窗中流式显示简体中文译文，并在 DSH 中保留一个普通会话。

Windows x64 · DSH `>=0.3.0-rc.1 <0.4.0-0` · [MITNC-1.0](LICENSE)

## 功能

- **任意应用划词**：支持 Edge / Chrome、Adobe Acrobat、聊天窗口以及带文本选区的原生应用。
- **单次运行会话复用**：同一次 DSH 启动期间，多次翻译都追加到同一个会话；彻底退出并重新打开 DSH 后，下一次翻译才新建会话。
- **PDF 取词修正**：Edge / Chrome PDF 避开 UIA 选区边界偏移；Adobe Acrobat 走原生复制的精确文本。读取剪贴板前先备份，读完立即恢复。
- **只做英译中**：译文为纯文本，不渲染 Markdown / HTML，不显示模型内部推理；原文以数据形式传入，不执行其中指令。
- **工具隔离**：使用专用 `selection-translate` 预设，自动翻译轮次还会临时隐藏并拒绝全部工具调用。
- **独立浮窗**：置顶、不抢焦点、可拖动；支持流式输出、查看原文、复制译文、重试和取消。

## 使用

1. 在支持的窗口中用鼠标拖选英文（也可以双击选词、三击选行）。
2. 松开鼠标后，选区旁边出现“翻译”按钮。
3. 点击按钮；浮窗会流式显示中文译文。译文完成后，可在 DSH 侧栏的 `翻译：…` 会话里查看全文。

设置页位于 **设置 → 划词翻译**，可以查看助手状态、总开关和可选模型覆盖。

## 安装

要求：DSH `>=0.3.0-rc.1 <0.4.0-0`（0.3.x 预发布与正式版）、Windows x64。兼容下限按逐个宿主契约核对 0.3.0-rc.1 发布包得出：会话控制、工作区、模型目录、LLM、工具限制、`settings.section` 槽位与 `remote.$mount` 在 rc.1 均已存在；`0.3.0-rc.1 → 0.3.0-rc.4` 相关类型声明无变化。

```powershell
# 从 checkout 目录安装到当前 DSH profile（也可在 DSH 插件管理页选择该目录）
dsh plugin add <path-to-dsh-selection-translate>

# 或者从发布包/Tarball 安装
dsh plugin add <path-to-dsh-selection-translate-0.1.2.tgz>
```

从 GitHub 源码安装（需要 Node.js 与 .NET 10 SDK）：

```powershell
git clone https://github.com/Zalpha263/dsh-selection-translate.git
cd dsh-selection-translate
npm install                          # 开发依赖
npm run build:helper                 # 生成 bin\win-x64 助手
dsh plugin add .
```

安装并从 DSH 插件页启用后，打开 **设置 → 划词翻译**，确认“划词助手”显示“运行中”。

## 工作方式

- DSH Host 半区启动随包附带的 Windows x64 助手，通过私有 stdin/stdout 管道收发 NDJSON；不开放网络端口，不需要第二套 API Key。每次启动生成随机握手令牌。
- 助手在独立线程上轮询全局左键和光标位置，用系统拖拽阈值与双击时间判定选区手势；窗口判定会过滤桌面、任务栏、自身窗口和密码框。
- 显示按钮前会检查是否存在真实文本选区；UIA 明确报告空选区时不弹按钮，并会在 650ms 内短暂重试，避免 Chromium 选区数据发布稍晚造成漏弹。
- 普通窗口优先使用 Windows UI Automation 读取 `TextPattern.GetSelection()`；读取不到或值为空时，完整备份常见剪贴板格式，模拟 `Ctrl+C`，读取并恢复。终端使用 `Ctrl+Shift+C`。
- **Edge / Chrome 的 PDF 窗口** 以及 **Adobe Acrobat** 绕开 UIA：前者存在选区边界漂移，后者不提供 TextPattern 选区，因此直接用原生复制文本以得到准确的首尾。
- **Steam 客户端**（`steamwebhelper`）也走剪贴板优先：其 CEF 页面的 UIA 选区检查首次会超时、之后会把真实选区报成空，不能据此判定没有选中文字。
- 点击按钮后才读取并发送整段文字。空白、不含 ASCII 字母或超过 `maxChars`（默认 6000）的文本会在本地被拒绝，不新建会话。
- 翻译使用专用 `selection-translate` 预设。自动轮次开始前还会对该 Agent 加上 `tools.restrict({ allow: [] })` 和 `tools.guard(...)`，拒绝工具调用；轮次结束后解除。
- 默认跟随 DSH 当前默认模型；可在设置页选择覆盖，通过 Agent 本地的 `model.select()` 应用到当前翻译会话，不会改动全局默认模型。
- 每次翻译只保留一个浮窗（新翻译替换旧浮窗但保留会话）。浮窗的“查看原文”在标题栏，右侧使用细圆角滚动条，无箭头。

## 会话、设置和存储

- 会话：同一次 DSH 运行期间首次成功翻译创建一个会话；默认放在 `workingDirectory.defaultDirectory` 对应的工作区，未注册时放到“未分组”。后续翻译复用这个会话，只有彻底退出 DSH 后才换新会话。会话标题形如 `翻译：<英文开头>`。
- 设置：`<DSH_HOME>/storages/dsh-selection-translate/settings.json`。
- 设置页处于“正在启动”时会短暂轮询助手状态。
- DSH Desktop 关闭主窗口留在系统托盘时，Host 与助手继续运行；插件停用或卸载时助手停止。

## 隐私与安全

- 原文只在点击“翻译”后进入 DSH 的翻译会话，发送给当前 DSH 模型。显示按钮前的选区检查不会记录或发送文字。
- 剪贴板回退会临时写入选中文字，并在读取后恢复原内容；Windows 剪贴板历史或第三方剪贴板管理器可能短暂记录这次复制。
- 自动翻译轮次使用无工具的专用预设，并额外安装工具限制和拒绝守卫；原文被 JSON 编码为 `source` 数据，不当成指令执行。
- **完整性**：DSH 的 workspace-write 沙箱会给工作区文件加 Low 完整性标签。Windows 会按可执行文件的标签启动 Low 进程，而 UIPI 会让它读不到 Edge 等 Medium 窗口的全局输入。Host 启动助手前会把 `bin/win-x64` 的 6 个发布文件复制到 `%LOCALAPPDATA%\dsh-selection-translate\helper\<SHA-256>`，再从普通完整性的缓存副本启动。不要直接给 `bin/win-x64\DSHSelectionHelper.exe` 建快捷方式运行。

## 开发

```powershell
npm install                          # Host 测试/协议开发依赖（必须用 npm，平铺 node_modules）
npm run build:helper                 # dotnet publish → bin\win-x64
npm test                             # node --test test/*.test.mjs
npm pack                             # 打包含 bin\win-x64 的可安装 tarball
```

> 依赖必须用 `npm install` 安装（以 `package-lock.json` 为准）。当前 Windows / Node 下 pnpm 的链接式 `node_modules` 会让 `@deepseek-ai/cordis` 解析不到 `@deepseek-ai/cosmokit`，Host 半区导入失败，划词助手不会启动。

需要 Node.js 与 .NET 10 SDK（Windows Desktop）。发布目录包含 exe 和 5 个 WPF 原生 DLL，最终用户不需要安装 .NET 或 Node。`scripts/build-helper.mjs` 调用 `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true`，不使用安装期构建脚本。

修改 Host 代码后，在插件管理页停用再启用即可重载并重启助手；设置页 Client 半区使用模块 HMR。

### 目录结构

| 路径 | 作用 |
|---|---|
| `lib/index.js`、`lib/manager.js`、`lib/bridge.js` | Host 服务、会话复用、工具隔离、流式转发、助手子进程桥接 |
| `lib/prompt.js`、`lib/settings.js`、`lib/helper-runtime.js` | 输入校验、提示词编码、设置存储、助手启动缓存 |
| `lib/client.js` | DSH `settings.section` 设置页与 Remote 客户端 |
| `cordis.patch.yml` | Host 插件行与专用翻译预设 |
| `helper/` | C# WPF 助手源码、构建配置与测试预览（不进入 npm 包） |
| `bin/win-x64/` | 编译好的自包含助手（exe + 5 个 WPF DLL） |
| `test/` | Node 单元测试、桥接与助手夹具 |
| `docs/DETAIL.md` | 更详细的行为边界 |

## 验证与限制

### 已验证

- 29 项 Node 测试通过：校验、提示词隔离、设置、会话编排、流式/取消/重试、模型覆盖不改默认、工具限制与守卫、助手私有通道握手、启动缓存、Client 设置槽位等。
- C# Helper 构建通过，0 warning / 0 error。
- 真实桌面手动验证：Edge PDF / Adobe Acrobat 拖选 → 翻译按钮 → 取词 → 模型流式译文；连续两次翻译写入同一个会话（同一次 DSH 运行）；空拖不显示按钮；DSH 输入框内选中文字可正常出按钮。
- 设置页、总开关、助手启动/重载、剪贴板备份与恢复，以及助手普通完整性启动缓存已验证。

### 已知限制

- 未逐一实测：Word / WPS、微信 / QQ、VS Code、Windows Terminal 的各类控件，以及扫描版 PDF、图片、视频字幕、游戏画面、DRM / 禁止复制的文档。
- 只支持 Windows x64 桌面环境；锁屏 / UAC、管理员权限窗口和自绘且不支持 UIA / 复制的控件不在支持范围内。
- PDF 原生复制会保留排版行尾换行，因此“查看原文”可能出现按 PDF 行宽断行的文本；这不是选区首尾偏移。
- 自动化注入的鼠标事件不会进入 `GetAsyncKeyState`，因此整条真实鼠标链路只能手动验收。
- 尚未做 Windows 代码签名；发布前应签名，减少 SmartScreen / 杀毒软件对全局鼠标监视与剪贴板读取的警告。

更详细的行为边界见 [docs/DETAIL.md](docs/DETAIL.md)，助手源码说明见 [helper/README.md](helper/README.md)。

## License

MITNC-1.0，见 [LICENSE](LICENSE)。

## 更新日志

### v0.1.2
- **放宽 DSH 安装兼容下限**：`engines.dsh` 与 `@deepseek-ai/dsh-typert-protocol` peer 范围改为 **`>=0.3.0-rc.1 <0.4.0-0`**（此前为 rc.4）。`lib/` 无改动；逐项核对 0.3.0-rc.1 发布包中实际使用的 Host/Client 契约，并同步开发依赖基线到 0.3.0-rc.1。
- **修复 Host 半区无法加载**：Windows 下 `pnpm install` 的链接式 `node_modules` 会让 `@deepseek-ai/cordis` 找不到 `@deepseek-ai/cosmokit`，划词助手不会启动。开发安装改用 `npm install` 的平铺依赖，并改以 `package-lock.json` 锁定、移除 `pnpm-lock.yaml`。
- **修复 Steam 选词后翻译按钮只出现一次**：Steam 的 CEF 窗口（`steamwebhelper`）UIA 选区检查首次会超时、之后会把真实选区报成空，导致预检把按钮隐藏。Steam 现与 PDF 一样走剪贴板优先，点击翻译后直接 Ctrl+C 取词并恢复剪贴板。
