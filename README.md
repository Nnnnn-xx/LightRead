# LightRead

一个 Windows 桌面阅读器。正文来自本地导入的书籍，或局域网里的 Legado Web 服务；阅读界面伪装成屏幕背景的一部分，可以随时消失、随时唤起。

给"不能在屏幕上看小说"的场合用：不进任务栏/托盘/Alt+Tab，不被录屏捕获，鼠标一移开就消失，回到原位双击唤回。

## 下载

到 [Releases](https://github.com/cangming99/LightRead/releases) 下载，两个包选一个：

| 文件 | 需要先装什么 |
|---|---|
| `...-win-x64-standalone.exe` | 什么都不用装，拷过去双击即用 |
| `...-win-x64-needs-dotnet10.exe` | [.NET 桌面运行时 10](https://dotnet.microsoft.com/download/dotnet/10.0) |

第一次启动会落在书架页：可以导入本机的 txt / epub 离线阅读，也可以在管理窗页面头的「服务端」中配置你的 Legado 服务端地址。

## 使用

| 操作 | 效果 |
|---|---|
| `Alt+H` | 总开关：关闭时窗口强制隐藏，其余快捷键一律失效 |
| `Alt+M` | 唤起管理窗：它不在任务栏，被盖住或最小化后用这条找回 |
| 鼠标移开阅读窗 | 自动隐藏，原位留一个唤起区 |
| 在唤起区内双击 | 唤回阅读窗 |
| 滚轮 | 翻页 |
| `←` / `→` | 上一页 / 下一页（只在阅读页显示着时占按键） |
| `↑` / `↓` | 上一章 / 下一章（只在阅读页显示着时占按键） |
| 阅读页左键 / 右键 | 下一页 / 上一页 |
| 阅读页左右键同按 | 书架 / 目录 / 设置 / 退出程序 |
| 按住拖动 | 移动阅读窗 |
| 管理窗页面头右侧「设置」 | 书架页与设置页互切（旁边那个「退出程序」是结束程序，标题栏的「关闭」只是收起管理窗） |
| 管理窗页面头「服务端」 | 看服务端状态：绿＝已连接、红＝连接失败、灰＝未配置；点开就在它下方展开面板，可就地填地址、测试连接、保存、重连 |

外观页顶部的「阅读窗行为」有两条：**窗口置顶**（关掉后会被别的窗口盖住）、**常显阅读页**（不随鼠标移开而隐藏，便于边改外观边看结果）。

## 能力

**伪装** 无边框，配色与字体全可配，能和背景融为一体；带放大镜的全局取色器；总开关关闭时强制隐藏且其余快捷键失效；隐藏后原位留一个唤起区，只有区内双击能唤回，区外双击完全穿透。

**阅读** 从 Legado 读书架、目录、正文，并把进度写回服务端；也可以把本机的 txt / epub 导入书库离线阅读——走同一个阅读界面，只是不写回服务端；阅读位置存为「章节 + 章内字符偏移」的锚点，改字号、行距、窗口大小都不会丢；滚轮翻页、方向键翻页翻章、目录层（带搜索与"回到当前章"）、可配的页脚进度。

**管理** 书架页与设置页（常规 / 外观 / 快捷键 / 目录规则），支持多套外观方案；页面头右侧「设置」与「返回书架」并排着「退出程序」，两个页面都能直接退出。服务端地址不在设置页，而在页面头那颗状态徽章里（两页共用同一行）——它就待在用到它的地方。

## 配置

配置写在 exe 同目录的 `config.json`，退出时保存，分两部分：

- **`Profiles`** —— 外观方案：背景色、文字颜色、字体、字号、行距、段间距、字距、正文与页脚的四边距、页脚显示内容
- **`Behavior`** —— 行为：服务端地址、快捷键、滚轮方向、段首缩进、两个窗口的位置与尺寸、管理窗主题、窗口置顶、阅读页常显

## 从源码构建

需要 .NET 10 SDK。

```powershell
dotnet run --project src/LightRead.App
dotnet build LightRead.sln
dotnet test LightRead.sln
```

打成可分发的单文件：

```powershell
# 自包含：目标机器不需要装运行时
dotnet publish src/LightRead.App/LightRead.App.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -o release/standalone

# 框架依赖：目标机器需要 .NET 桌面运行时 10
dotnet publish src/LightRead.App/LightRead.App.csproj -c Release -r win-x64 `
  --self-contained false -p:PublishSingleFile=true `
  -o release/lite
```

## 结构

```
src/LightRead.App           WPF 界面与 Win32 互操作
src/LightRead.Core          与界面无关的逻辑（配置、Legado 客户端、清洗、分页、状态机）
tests/LightRead.Core.Tests  单元测试
tools/IconGen               图标生成器
assets/                     图标源文件与 .ico
CONTEXT.md                  术语表
```

## 致谢

[gedoor/legado](https://github.com/gedoor/legado) —— 开源阅读项目。本项目的 Legado 服务端对接（书架、目录、正文、进度写回）依据它的接口与数据结构实现，感谢作者 gedoor 与所有贡献者。
