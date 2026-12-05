# QuickNote · Windows 桌面悬浮便签

> 打断当下 1 秒内记下来，处理完 1 秒内划掉。
> 按 `Windows桌面便签_悬浮胶囊方案书.md` v1.0 实现，VS2015 / .NET Framework 4.5 / C# / WinForms + GDI+ 自绘。

## 一、直接运行

双击 **`dist/QuickNote.exe`**（单文件、免安装、无需管理员权限、不联网）。
启动后不弹主窗口，只在系统托盘驻留，并在**主屏工作区右下角**出现半透明胶囊。

| 操作 | 效果 |
|------|------|
| `Ctrl + ;` | 唤出无边框输入框（**也可按 `F5`**；被占用时自动换备用键，见下） |
| `Ctrl + Shift + L` | **打开 / 收起任务列表**（**也可按 `F7`**；被占用时自动换 `Ctrl + Alt + L`） |
| `F1` | **快速截图**：框选区域 → 自动复制到剪贴板 + 存 PNG（备用 `Ctrl + Shift + F1`） |
| `F3` | **贴图**：把剪贴板图片钉在屏幕上置顶显示（备用 `Ctrl + Shift + F3`） |
| 输入后 `Enter` | 保存；焦点自动回到打断前的窗口 |
| `Shift + Enter`（输入时） | **换行**，可记多行内容；`Enter` 仍是一键提交 |
| `Tab`（输入时） | **一键切换 待办 / 灵感**，输入框左上角实时显示当前类型 |
| `!点子` | **灵感的最快捷写法**：一个 `!` 前缀即可，不必敲 `#idea` |
| `#idea` / `#灵感` | 兼容老写法，仍然存为灵感 |
| `#todo` / `#待办` 或无前缀 | 存为待办（默认） |
| `Esc` / 点击别处 | 丢弃输入并归还焦点 |
| 单击胶囊 | 展开 / 收起任务面板 |
| 悬停胶囊右侧总数徽章 | 停留约 0.2 秒即**展开列表预览**（不抢焦点、徽章高亮）；**光标移开自动收起**，无需点击 |
| 拖动胶囊 | 换位置；**松手时贴住屏幕上/左/右边缘会自动缩进**（只露一小截，鼠标靠近滑出、离开缩回，拖回中间恢复完整；靠上时列表改为向下展开） |
| 双击托盘图标 | 唤出输入框 |
| 托盘右键 | 快速记录、**快速截图**、**贴图**、**打开 / 收起列表**、显隐胶囊、查看仓库、重置位置、**修改热键…**、**重新注册热键**、打开数据目录、**开机自动启动**、退出（最底部显示版本号） |
| 面板内滚轮 | 列表滚动 |
| 面板内 `Esc` | 收起面板 |
| 面板内搜索框 | **清单和仓库都有**，实时过滤（清单视图 v1.8.0 起也可搜索） |
| 双击面板条目 | **直接编辑文字**：Enter 保存，Esc / 点击别处取消；清单和仓库都支持 |
| 点击圆形勾选框 | 划线变灰 + 5 秒内可撤销；**再点一次同一个勾即取消完成** |
| 灵感行的「升级 / 归档」 | 转为待办 / 移入仓库 |
| 面板右上「仓库」 | 检索历史，可恢复或彻底删除 |

托盘菜单的「查看仓库」会直接以仓库视图打开面板。

### 关于列表里的「来自：元宝」

这是方案书的 **打断快照**：按 `Ctrl + ;` 的瞬间，程序记下当时前台窗口的标题（你正在用的软件名），写进便签的 `sourceWindow` 字段，显示在列表第二行小字里，方便回想起"当时是在哪记的"。「来自：元宝」就是你在元宝/WorkBuddy 窗口里按的快捷键。

不需要就关掉：把 `%LOCALAPPDATA%\QuickNote\config.json` 里的 `"showSourceWindow": true` 改成 `false`，重启生效。改的是显示，数据本身仍会记录。

### 自动保存与开机自启

- 每次新增 / 勾选 / 撤销 / 归档都会**立刻异步写盘**，重启电脑记录仍在；不需要手动保存。
- 数据存在 `%LOCALAPPDATA%\QuickNote\`，写入前先备份到 `.bak`，主文件损坏会自动回退恢复。
- **开机自启**：托盘右键勾选「开机自动启动」，写入当前用户的 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`（不需要管理员权限），下次登录 Windows 自动驻留托盘。状态以注册表为准，菜单可随时取消。

### 快速截图与贴图（Snipaste 风格）

- **`F1` 快速截图**：屏幕原样显示、任意位置拖框 → 图片**自动复制到剪贴板**，同时存 `%LOCALAPPDATA%\QuickNote\Screenshots\截图_时间.png`。保存后右下角会弹出提示气泡，**点击气泡即可打开所在文件夹并选中这张截图**（气泡显示 5 秒）。适合只截一屏、马上 `Ctrl + V` 粘贴的场景。
- **`F3` 贴图**：把剪贴板里的图片**钉在屏幕上**置顶显示，不抢当前窗口焦点。左键拖动移动，**滚轮缩放**，右键菜单可关闭、取消置顶、放大/缩小/实际大小、调不透明度（100/75/50%）、复制图片、另存为 PNG。可同时贴多张，错落排列。
- 典型组合：`F1` 框选截图 → `F3` 把刚截的图钉在旁边对照 → 用完右键关闭。

### 热键在部分电脑失效的处理

四组热键（记录 / 列表 / 快速截图 / 贴图）都采用**主键 + 备用键**：主键注册被占用时自动尝试备用键。记录 `Ctrl + ;` → `Ctrl + Shift + Space`，列表 `Ctrl + Shift + L` → `Ctrl + Alt + L`，快速截图 `F1` → `Ctrl + Shift + F1`，贴图 `F3` → `Ctrl + Shift + F3`。切换时会气泡提示。

记录和列表另有两个**第二快捷键**：`F5` 唤出输入框、`F7` 打开 / 收起列表。它们与主键**同时注册、同时生效**（不是"主键失败才顶上的备用键"），托盘菜单显示成「`Ctrl + ;` / `F5`」。第二键被别的程序占用时只提示一行，不影响主键；把 `config.json` 里的 `hotkeySecond` / `hotkeyListSecond` 设为 `null` 可单独关掉。

**托盘菜单上的文字就是当前真正生效的按键**——按了没反应时先看这里。不想手动改 `config.json`，直接用托盘右键**「修改热键…」**：点「修改」后按下新组合键（单键 / 组合键均可），Enter 确认、Esc 取消，保存立即生效；被占用会提示，另有「恢复默认」一键还原。若全部被占用，用托盘菜单操作，或改 `%LOCALAPPDATA%\QuickNote\config.json` 后点「重新注册热键」立即生效；安装/卸载输入法或远程桌面后热键可能被系统回收，「重新注册热键」可立即重试，不必重启程序。窗口句柄因 DPI 切换重建时也会自动重新注册。版本号显示在托盘菜单最底部（灰色不可点）与托盘悬停提示里。

## 二、方案书功能对照

| 方案书模块 | 优先级 | 实现情况 |
|------------|--------|----------|
| 全局热键 `Ctrl + ;` | P0 | 已实现；被占用时自动回退 `Ctrl + Shift + Space` 并气泡提示（截图、列表同样有备用键） |
| 打开列表热键 | - | 新增 `Ctrl + Shift + L`（备用 `Ctrl + Alt + L`），与点击胶囊等效 |
| 快速输入（回车/Esc） | P0 | 已实现，滑入淡入动画、`Tab` 类型切换、`!` 灵感前缀、失焦取消 |
| 焦点归还 | P0 | `AttachThreadInput` + `SetForegroundWindow`，失败时模拟一次 Shift 按键 |
| 悬浮胶囊（计数） | P0 | GDI+ 自绘，NOACTIVATE 不抢焦点，悬停放大，1 秒轮询重新断言 Topmost；新增上/左/右边缘贴边自动缩进（手机悬浮球式） |
| 任务列表 / 勾选 / 撤销 | P0 | 自绘列表，勾选动画 + 划线渐隐 + 5 秒倒计时；勾选框再点一次即取消 |
| `#todo` / `#idea` 区分 | P1 | 已实现并简化为 `Tab` / `!`，兼容原前缀与中文前缀 |
| JSON 持久化 + 备份 | P1 | `notes.json` / `.bak` / `archive.json`，原子写 + 异步串行 + 损坏回退 |
| 多屏 / DPI | P1 | `WorkingArea` 定位（兼容负坐标），`app.manifest` 声明 PerMonitorV2，处理 `WM_DPICHANGED` |
| 置顶守护 | P1 | 1 秒定时器 `SetWindowPos(HWND_TOPMOST)` |
| 打断快照 | P2 | 记录前台窗口标题，列表第二行显示「来自：xxx」，可关闭显示 |
| 热键自定义 | P2 | `config.json` 可改四组热键及其第二快捷键（`F5` / `F7`）、撤销秒数、胶囊边距、是否显示来源、开机自启 |
| 单实例 | - | Mutex + `RegisterWindowMessage` 广播，二次启动唤起已有输入框 |
| 归档仓库 | - | 已完成 / 已归档条目检索、恢复、彻底删除 |
| 开机自动启动 | - | 托盘菜单开关，写当前用户 Run 注册表项 |
| 快速截图 / 贴图 | - | `F1` 框选截图直接复制存档；`F3` 把剪贴板图片钉在屏幕上，可拖动/缩放/置顶 |

刻意不做的部分与方案书一致：无提醒弹窗、无标签体系、无 AI 分类、无云同步、无登录。截图只保留 `F1` 单屏框选 + `F3` 贴图，不提供自动滚屏长截图。

## 三、数据与配置

数据目录：`%LOCALAPPDATA%\QuickNote\`（可在托盘菜单一键打开）。

```
notes.json          活跃便签
notes.json.bak      每次写入前的备份快照
archive.json        已完成 / 已归档历史
config.json         首次启动自动生成（模板见仓库根目录 config.json）
Screenshots\        快速截图 PNG 输出目录（首次截图时创建）
```

单条记录：

```json
{
  "id": "550e8400e29b41d4a716446655440000",
  "text": "回复张三邮件",
  "type": "todo",
  "createdAt": "2026-12-03T10:30:00",
  "completedAt": null,
  "archivedAt": null,
  "sourceWindow": "Outlook - 收件箱",
  "dueAt": "2026-12-05T15:00:00"
}
```

`dueAt` 为可选字段：由口语化时间（如"今天下午3点交报表"）自动识别写入，带时间的条目在清单中置顶；无时间的老数据不含该字段。

`config.json` 字段（改完重启生效；`autoStart` 建议用托盘菜单改）：

| 字段 | 默认值 | 说明 |
|------|--------|------|
| `hotkey.ctrl/alt/shift/win` | ctrl=true，其余 false | 记录热键修饰键 |
| `hotkey.key` | `OemSemicolon` | `System.Windows.Forms.Keys` 枚举名，`;` = `OemSemicolon` |
| `hotkeyFallback` | `Ctrl+Shift+Space` | 首选热键被占用时自动切换 |
| `hotkeyList` | `Ctrl+Shift+L` | 打开 / 收起列表热键 |
| `hotkeyListFallback` | `Ctrl+Alt+L` | 列表热键被占用时的备用键 |
| `hotkeySecond` | `F5` | 快速记录的第二快捷键（与 `hotkey` 同时生效；设 `null` 关闭） |
| `hotkeyListSecond` | `F7` | 打开 / 收起列表的第二快捷键（设 `null` 关闭） |
| `hotkeySnip` | `F1` | 快速截图热键 |
| `hotkeySnipFallback` | `Ctrl+Shift+F1` | 快速截图备用键 |
| `hotkeyPin` | `F3` | 贴图热键 |
| `hotkeyPinFallback` | `Ctrl+Shift+F3` | 贴图备用键 |
| `undoSeconds` | `5` | 勾选后的可撤销窗口（1~60） |
| `capsuleMargin` | `18` | 胶囊距工作区右/下边缘像素 |
| `showSourceWindow` | `true` | 列表/输入框是否显示打断快照 |
| `autoStart` | `false` | 开机自启；程序启动时会以注册表实际状态为准 |

> 若主数据文件损坏，程序会把它重命名为 `notes.json.corrupt-<时间戳>` 保留，再从 `.bak` 恢复，并通过托盘气泡提示。

## 四、编译

| 方式 | 命令 |
|------|------|
| VS2015 | 打开 `QuickNote.sln`，Release / Any CPU 生成 |
| 一键脚本（推荐） | 双击 `build.bat`，自动选 MSBuild 或 `dotnet build`，并复制单 exe 到 `dist/` |
| 命令行 | `dotnet build QuickNote.sln -c Release` |
| 冒烟测试 | `dotnet build QuickNote.sln -c Release` 后运行 `QuickNote.Tests\bin\Release\QuickNote.Smoke.exe` |

两个 `.csproj` 都是 VS2015 经典格式（`ToolsVersion=14.0`，`v4.5`），源码只用 C# 5 语法，不依赖任何 NuGet 包，因此 Release 产物只有 `QuickNote.exe` 一个文件。`QuickNote.ico` 由 `tools/make_icon.py`（纯标准库）生成，可随时重做。

> 如果 `build.bat` 最后一步提示"文件正在使用"，说明你正运行着 QuickNote：先从托盘右键退出，再重跑脚本。新版替换时旧 exe 会被移到 `dist/backup/` 保留，不会打断正在运行的窗口。

## 五、项目结构

```
QuickNote.sln
├── QuickNote/
│   ├── Program.cs            单实例 Mutex、入口
│   ├── MainForm.cs           隐藏宿主：托盘、双热键、开机自启、截图调度
│   ├── NativeMethods.cs      Win32 / DWM API、焦点归还、置顶断言、滚轮模拟
│   ├── HotKeyManager.cs      热键注册与回退
│   ├── NoteItem.cs           数据模型（DataContract）
│   ├── JsonHelper.cs         DataContractJsonSerializer 封装 + 原子写
│   ├── AppConfig.cs          config.json 读写与默认值补齐
│   ├── DataManager.cs        JSON 仓、备份、异步写、撤销/归档状态机
│   ├── Theme.cs              色板、字体、圆角与绘制辅助
│   ├── CapsuleForm.cs        悬浮胶囊
│   ├── InputForm.cs          快速输入框（Tab 切换 / ! 前缀）
│   ├── TaskPanelForm.cs      任务面板（清单 / 仓库）
│   ├── ScrollCapture.cs      框选遮罩 + 抓屏辅助（供 F1 快速截图复用；滚动截图入口已取消）
│   ├── app.manifest          DPI PerMonitorV2 + asInvoker
│   └── QuickNote.ico         exe / 托盘图标
├── QuickNote.Tests/          数据与截图 / 胶囊热区冒烟测试（41 项，隔离临时目录）
├── tools/make_icon.py        图标生成脚本
├── preview/quicknote-preview.html   浏览器交互原型（已同步 Tab / ! / 再点取消）
├── config.json               配置模板
├── build.bat                 一键编译
└── dist/QuickNote.exe        单文件交付物
```

## 六、实现取舍（与方案书的差异）

1. **毛玻璃**：`DwmEnableBlurBehindWindow` 仅在 Win7 Aero 调用；Win10/11 已移除该模糊效果，统一降级为 `Form.Opacity` 半透明 + 圆角 `Region` + 细边框高光（方案书 4.2 / 第十节允许的降级方案）。这样输入/面板里的 WinForms 子控件仍可正常交互，不会被分层窗口吞掉。
2. **JSON 库**：用 .NET 内置 `DataContractJsonSerializer`，不装 Newtonsoft，保证离线可编译、单 exe 免安装；时间字段用 ISO 字符串而非 `\/Date(...)\/`，文件可读。
3. **任务面板**：采用 GDI+ 全自绘而非控件堆叠，勾选动画、划线渐隐、悬停命中、滚动条都能精确控制；拖拽排序（方案书标注「可选」）未做。
4. **面板展开动画**：实现为淡入 + 10px 上移，未做 0.96→1 的整体缩放（每帧改 Size 需重建 Region 与布局，代价明显高于收益）。
5. **焦点归还**：展开面板时记录前台窗口，仅「再次点击胶囊收起」时归还；点击外部自动收起时不强抢焦点。
6. **异步写**：每次改动调度一个后台任务，`lock` 串行、临时文件原子替换；写前备份。快速连续输入会产生多次有效快照，不会丢数据。
7. **灵感输入**：方案书的 `#idea` 前缀保留为兼容写法，日常改用 `Tab` 切换或 `!` 单字符前缀；优先级为前缀 > Tab > 默认待办。
8. **框选截图**：不引入 OpenCV/AForge，直接用 GDI+ 抓屏，保持零 NuGet 依赖与单 exe。`WH_MOUSE_LL` 低级钩子解决透明层不接收鼠标的问题，任意位置按下左键即可起框；`ScreenSnip` 复用 `ScrollCapture` 的框选与抓屏方法。
9. **Tab 切换**：按键在 `ProcessCmdKey` 里拦下（早于 TextBox 焦点导航）；此前放在 `OnKeyDown + KeyPreview` 会被 Tab 焦点切换吞掉，表现为"按了没反应"。
10. **热键失效**：四组热键（记录 / 列表 / 快速截图 / 贴图）都注册主键 + 备用键，注册失败立即换备用并在托盘菜单显示实际生效的组合；记录与列表另各注册一个**第二快捷键**（`F5` / `F7`，独立热键 ID 并行注册、同时生效）；句柄重建（`WM_DPICHANGED` / 系统刷新）时自动重新注册，托盘另有「重新注册热键」入口。
11. **贴边缩进**：`CapsuleForm` 保持完整窗体尺寸，贴边时只把 `Location` 向屏外平移（左右露 32px、顶部露 8px），鼠标进入滑出、离开缩回，松手 46px 内吸附上/左/右边缘；打开列表前 `EnsureDeployed()` 临时滑出，靠上时面板改为向下展开。拖动中先取消吸附，不被动画抢占位置。悬停判断使用**固定展开热区 + 140ms 离开迟滞**，不再依赖移动窗口的 `MouseEnter/Leave`，避免鼠标贴边时"弹出→离开→缩回→进入"的抖动。
12. **快速截图 / 贴图**：`ScreenSnip.cs` 复用框选与抓屏，截图即复制 + 存档；贴图窗口用 `WS_EX_NOACTIVATE + ShowWithoutActivation` 不抢焦点，`TextureBrush` 缩放绘制，右键菜单提供关闭 / 置顶 / 缩放 / 透明度 / 复制 / 另存为。

## 七、验证结果（本机 2026-12-03）

| 检查项 | 结果 |
|--------|------|
| `dotnet build QuickNote.sln -c Release` | 0 error / 0 warning（Release 已开启 `TreatWarningsAsErrors`） |
| 产物 | `QuickNote.exe` 85,504 字节，单文件；`PerMonitorV2` / `dpiAware` / `asInvoker` 均已嵌入 manifest |
| 冒烟测试 | 41 passed / 0 failed（JSON 往返、备份、撤销、归档、损坏恢复、自定义配置、热键备用键缺省补齐、重叠检测与拼接去重、相同帧判重与反向断言、胶囊总数徽章悬停热区） |
| GUI 启动冒烟 | v1.5.2 完整版前台运行 5 秒无崩溃、进程已清理；本次 v1.6 因旧实例占着单实例锁未重复启动 GUI，新 exe 已与 `bin/Release` 校验 SHA256 一致 |
| 一键构建 | `build.bat` 0 error / 0 warning；若 `dist\QuickNote.exe` 被运行中的实例占用，会改写到 `dist\QuickNote-new.exe` 并提示 |
| 浏览器原型 | 内联 JS 通过 `node --check`，无外部依赖（file:// 直接打开） |

## 八、已知限制

- 热键 `Ctrl + ;` 若被输入法/其他软件占用，程序会自动回退到 `Ctrl + Shift + Space`；四组热键都有备用（`F1`/`F3` 被占用时换 `Ctrl+Shift+F1` / `Ctrl+Shift+F3`）。第二快捷键 `F5` / `F7` 与主键同时生效，被占用时只在气泡里提示一行、不影响主键。全部冲突时只能用托盘菜单或改 `config.json`；托盘菜单显示的是实际生效按键。
- 胶囊默认落在主屏右下角，可拖动到任意屏幕；**拖动后位置会记住**，重启回到原地（贴边缩进状态一并恢复）；托盘「重置胶囊位置」回默认并清除记忆。保存的坐标不在任何屏幕内（如副屏被拔掉）时自动回退默认位置。
- 开机自启注册的是**当时的 exe 路径**；移动 `QuickNote.exe` 后需先取消再重新勾选一次。
- `F1` 只截当前一屏，不支持自动滚屏长截图；截图框选时屏幕保持原样、不压暗。
- 贴图只认**剪贴板里的位图**；复制的是文件、文字或矢量图时 `F3` 会提示无图。贴图窗口是置顶小窗，`Alt+Tab` 中不会出现；关闭前会一直显示。
- 低级鼠标钩子需要 Windows 消息循环；截图过程中不要结束 QuickNote，否则钩子自动卸载、本次截图作废。
- 30 天自动清理已完成历史未启用（方案书标注可选），避免误删；可在仓库里手动删除。
- 数据全部本地明文存储，未加密；便签若含敏感内容请注意本机访问控制。
