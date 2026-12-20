# 桌面抽屉 DeskDrawer

> 像安卓手机桌面那样，把 Windows 桌面上散落的图标收进一块块有名字、可缩放、可折叠的「抽屉」里；**不用打开，双击里面的图标就能直接启动**。每个抽屉背后是一个真实的磁盘目录，内容和目录双向同步。

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-blue)
![.NET](https://img.shields.io/badge/.NET-10.0-purple)
![Release](https://img.shields.io/github/v/release/Ransqi/DeskDrawer)
![Made with GLM](https://img.shields.io/badge/Made%20with-GLM%205.4-6d5ce7)

**本项目基于 [GLM 5.4](https://z.ai)（智谱 Z.ai）大模型制作**：功能设计、全部 C# / WPF / PowerShell 代码，以及自动化验证脚本，均由 GLM 5.4 驱动的 ZCode 编写完成。

## 下载安装

无需安装器，解压即用。到 [Releases](https://github.com/Ransqi/DeskDrawer/releases/latest) 下载：

| 安装包 | 适合 | 说明 |
|---|---|---|
| `DeskDrawer-<版本>-win-x64.zip` | **推荐，大多数人** | 自包含单文件，免安装 .NET 运行时，体积稍大 |
| `DeskDrawer-<版本>-win-x64-framework-dependent.zip` | 系统里已装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) | 体积小（约 1 MB） |

1. 下载并解压 zip；
2. 运行里面的 `DeskDrawer.exe`，首次运行会在主显示器右上角创建一个名为「常用」的示例抽屉；
3. 把桌面上的图标拖进抽屉——它们会被**移动**到抽屉对应的目录里，桌面上就清爽了。

> Windows SmartScreen 可能会提示「已保护你的电脑」（未做代码签名的常见提示），点「更多信息 → 仍要运行」即可。

再次启动程序（或双击托盘图标）会打开设置窗口。从旧版 `DesktopFolders` 升级时，配置会从 `%APPDATA%\DesktopFolders` 自动迁移。

## 平台支持

| 平台 | 支持情况 |
|---|---|
| Windows 10 / 11（x64） | ✅ 支持 |
| macOS | ❌ **不支持** |
| Linux | ❌ 不支持 |

**为什么不支持 macOS**：本项目基于 WPF + Win32——桌面图标层级管理、鼠标穿透、托盘、注册表启动项全部依赖 Windows 专有机制，WPF 本身也只在 Windows 上运行。**从源码打包同样只能在 Windows 上进行**（需要 .NET 10 SDK），macOS 上无法把本项目编译成 macOS 应用，也没有跨平台移植计划。

## 功能一览

| 你的需求 | 实现方式 |
|---|---|
| 多个图标收紧到一个抽屉 | 桌面上的圆角半透明面板，可以建任意多个。把桌面 / 资源管理器里的文件、快捷方式、文件夹**拖进面板**即收纳 |
| 区域有名称，可放大缩小 | 右键标题栏重命名；拖 8 个边 / 角缩放（尺寸自动对齐到整数个图标列）；可**折叠**成一枚安卓风格的小图标 |
| 随 Windows 启动 | 「开机自动启动」开关，写入当前用户启动项，不需要管理员权限 |
| 每个抽屉可指定存储目录 | 新建时可填名称 + 目录（默认在 `文档\桌面文件夹\` 下），也可以绑定任意已有目录 |
| 遮挡 / 不遮挡桌面 | 每个面板可选 **悬浮遮挡** 或 **鼠标穿透**（面板可见，但空白处不拦截鼠标，点击落到桌面） |
| 不打开即可启动 | 面板里的图标双击直接打开；单击选中，Enter 打开 |
| 其它 | 托盘图标、单实例、目录实时同步、多显示器与高 DPI 适配、Explorer 重启后自动恢复 |

## 快速开始

1. 运行 `DeskDrawer.exe`（见上文「下载安装」）。
2. 把桌面上的图标拖进抽屉收纳。
3. 双击抽屉里的图标即可启动。

## 操作说明

### 抽屉面板

| 操作 | 效果 |
|---|---|
| 拖动标题栏 | 移动面板 |
| 拖动四边 / 四角 | 缩放；宽高自动对齐到整数个图标列 / 行 |
| 双击标题栏，或点右上角 `—` | 折叠成小图标（显示前 4 个图标的 2×2 预览 + 名称） |
| 双击折叠后的小图标 | 展开回原来的尺寸 |
| 右键标题栏 / 空白处 | 面板菜单：在资源管理器中打开、新建子文件夹、粘贴、重命名、更改目录、显示模式、图标大小、折叠、设置、从桌面移除 |
| F2 | 重命名抽屉（选中了图标时重命名该图标） |
| Ctrl + V | 把剪贴板里的文件粘贴进目录 |

位置、大小、折叠状态、显示模式、图标大小都会自动保存，重启后原样恢复。
「从桌面移除」只是移除面板，**不会删除**目录里的文件。

### 图标

| 操作 | 效果 |
|---|---|
| 双击 | 打开（程序、文件、快捷方式、文件夹、网址快捷方式） |
| 单击 | 选中；Enter 打开 |
| 右键 | 打开 / 打开文件所在位置 / 重命名 / 删除 / 属性 |
| Delete | 删除到回收站 |
| 拖到桌面或资源管理器 | 把文件从面板拖出去 |

### 拖放规则

| 方向 | 默认 | 按住 Ctrl | 按住 Shift | 按住 Ctrl + Shift |
|---|---|---|---|---|
| 拖**进**面板 | 移动（可在设置里改为复制） | 复制 | 移动 | 创建快捷方式 |
| 拖**出**面板 | 复制 | 复制 | 移动 | 创建快捷方式 |

把浏览器里的网址拖进面板，会在目录里生成一个 `.url` 网页快捷方式。
拖拽经过面板时，面板上会显示「移动到「xx」」之类的落点提示。

### 显示模式：遮挡与穿透

两种模式下面板都停留在**桌面图标之上、普通窗口之下**：不会挡住你正在用的程序，不进任务栏和 Alt + Tab，也不会在启动时抢焦点。Win + D「显示桌面」之后面板依然可见。

- **悬浮遮挡**：面板是一块实体，下方的桌面图标被盖住、点不到。
- **鼠标穿透**：面板仍然可见，但鼠标落在面板的**空白处**时，点击会直接穿到下面的桌面（被盖住的桌面图标透过空白处仍然可以点）。图标、标题栏、滚动条、缩放手柄照常响应。
  拖着文件经过面板时穿透会自动暂停，文件不会误落到桌面上。

新面板沿用设置里的默认模式；已有面板可以在它自己的右键菜单里单独调整。

## 设置

右键托盘图标 → 设置，或再次启动程序：

- **开机自动启动**：写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，不需要管理员权限。应用换了位置后，下次启动会自动修正路径。
- **新建文件夹的默认目录**、**默认拖入方式**、**默认显示模式**、**默认图标大小**：只影响之后新建的文件夹。
- **显示隐藏文件和系统文件**：对所有面板立即生效。
- **桌面上的文件夹**：新建、编辑（改名 / 更改目录）、定位（面板边框高亮一下）、从桌面移除。

托盘菜单还有「显示 / 隐藏全部面板」，想临时清空桌面或做演示时用。

## 数据与配置

| 位置 | 说明 |
|---|---|
| `%APPDATA%\DeskDrawer\config.json` | 面板布局、设置 |
| `%APPDATA%\DeskDrawer\log.txt` | 运行日志，排查问题时看 |
| `文档\桌面文件夹\<名称>\` | 新建文件夹的默认存储位置（可改） |

- **便携模式**：在 `DeskDrawer.exe` 旁边放一个 `config.json`，配置就读写这个文件。
- **从旧版 DesktopFolders 升级**：首次运行时自动把旧目录 `%APPDATA%\DesktopFolders\config.json` 复制过来，无需手动操作。
- 命令行参数：
  - `--data-dir <目录>`：指定数据目录。
  - `--autostart on|off`：只设置 / 取消开机启动，然后退出。
- 同一个数据目录只允许一个实例；再次启动时会唤出已有实例的设置窗口。
- 目录被删除时面板会显示「目录不存在」，可以一键重建或改绑；目录被改名时面板会自动跟随。
- 配置文件损坏时会先备份成 `config.json.bad-<时间>`，再重建。

## 从源码构建与打包

> ⚠️ 仅限 **Windows**。WPF 项目无法在 macOS / Linux 上编译（见上文「平台支持」）。

环境要求：Windows 10 / 11 + [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。项目**不依赖任何第三方 NuGet 包**，clone 即可构建。

```powershell
git clone https://github.com/Ransqi/DeskDrawer.git
cd DeskDrawer

dotnet build -c Debug                 # 调试构建，产物在 bin\Debug\net10.0-windows\

.\build.ps1                           # 发布到 .\publish\（框架依赖，体积小）
.\build.ps1 -SelfContained            # 发布为自包含单文件，免安装运行时
```

两种发布模式的产物和分发方式：

| 模式 | 命令 | 产物 | 目标电脑要求 |
|---|---|---|---|
| 框架依赖 | `.\build.ps1` | `publish\` 目录（约 1 MB） | 需安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) |
| 自包含 | `.\build.ps1 -SelfContained` | `publish\DeskDrawer.exe` 单文件 | 无（免装运行时） |

想自己打出和 Release 页一样的 zip 包：

```powershell
# 框架依赖版：把 publish 目录压成一个 zip
Compress-Archive -Path publish\* -DestinationPath DeskDrawer-win-x64-framework-dependent.zip

# 自包含版：产物本身就是单个 exe，直接分发即可；也可以再压一层
Compress-Archive -Path publish\DeskDrawer.exe -DestinationPath DeskDrawer-win-x64.zip
```

## 自动化验证

`tools\verify.ps1` 会启动一个使用独立数据目录的测试实例（不碰正式配置），逐项检查桌面层级、鼠标穿透、目录同步、双击启动、重命名、删除、折叠、右键菜单、拖动缩放、设置窗口、单实例和开机启动项，并输出截图到 `tools\out\`。

```powershell
dotnet build -c Debug                 # 先构建
powershell -NoProfile -ExecutionPolicy Bypass -File tools\verify.ps1                       # 全部
powershell -NoProfile -ExecutionPolicy Bypass -File tools\verify.ps1 -Tests zorder,hit     # 指定项目
```

其中鼠标和键盘相关的项目会注入**真实输入**：脚本每次点击前都会确认光标确实落到了目标位置、且目标处就是测试面板，发按键前确认目标窗口是前台窗口，不满足就跳过。测试期间请不要操作鼠标键盘。被其它窗口挡住的面板会显示 `SKIP`，属于正常现象。

## 目录结构

```
├── App.xaml / App.xaml.cs     WPF 应用入口
├── AppHost.cs                 启动编排：单实例、托盘、首跑示例、面板创建
├── Models/                    配置模型（Config.cs、ItemEntry.cs）
├── Services/
│   ├── DesktopLayer.cs        桌面层级：面板始终钳制在桌面图标之上
│   ├── ConfigService.cs       配置读写、数据目录解析（含旧版迁移）
│   ├── FolderWatcher.cs       目录实时同步（防抖）
│   ├── FileOperations.cs      拖放 / 粘贴的复制、移动、快捷方式创建
│   ├── IconService.cs         系统图标缓存
│   ├── AutoStartService.cs    开机自启动
│   └── NativeMethods.cs       Win32 互操作
├── Views/                     面板窗口、设置窗口、对话框
├── Themes/Styles.xaml         样式
└── tools/                     图标生成、自动化验证脚本
```

## 已知限制

- 「此电脑」「回收站」这类不在文件系统上的系统图标，目前不能直接拖进面板（它们不是文件）；需要的话请先在桌面创建快捷方式。
- 「重命名」抽屉只改显示名称，不改磁盘上的文件夹名。
- 一个目录里有成百上千个文件时，图标加载需要一点时间。

## 实现说明

C# + WPF（.NET 10），托盘使用 WinForms 的 `NotifyIcon`，没有其它依赖。

最核心的一点是**桌面层级**：面板是无边框的分层窗口，启动后改成了工具窗口（不进任务栏 / Alt + Tab，也没有隐藏的 owner）。程序找到承载桌面图标的窗口（`SHELLDLL_DefView` 所在的 `Progman` 或 `WorkerW`），在 `WM_WINDOWPOSCHANGING` 里把面板的插入位置始终钳制到它的正上方——点击激活、`SetForegroundWindow`、Win + D 都无法把面板顶到其它窗口之上或压到桌面之下；另有前台切换钩子和 250ms 巡检，在桌面窗口被抬升后把面板复位。这个思路参考了 [Rainmeter](https://github.com/rainmeter/rainmeter)。

「鼠标穿透」通过按需给窗口加 / 去 `WS_EX_TRANSPARENT` 实现：光标落在图标、标题栏、滚动条、缩放手柄上时面板接收鼠标，落在空白处时对鼠标透明。

## 致谢

- **[GLM 5.4](https://z.ai)（智谱 Z.ai）** —— 本项目由 GLM 5.4 大模型驱动的 ZCode 制作，包括本 README。
- [Rainmeter](https://github.com/rainmeter/rainmeter) —— 桌面层级钳制思路的参考来源。

## 许可证

本项目尚未附加开源许可证（默认保留所有权利）。如需在自有项目中使用，请先与作者确认。
