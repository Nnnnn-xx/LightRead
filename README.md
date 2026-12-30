<p align="center">
  <img src="./assets/readme/hero.svg?v=3" width="100%" alt="LightRead — 融进背景的 Windows 桌面阅读器">
</p>

LightRead 是一个 Windows 桌面阅读器。正文来自本地导入的 txt / epub，或局域网中的 Legado Web 服务。阅读界面伪装成屏幕背景的一部分，随时隐藏，原位唤回。

适用于不便在屏幕上阅读小说的场景：不进入任务栏 / 托盘 / Alt+Tab，不被录屏捕获，鼠标移开后自动隐藏，在唤起区三击唤回。

## 界面

<p align="center">
  <img src="./assets/readme/manage.png" width="100%" alt="管理窗 · 书架">
</p>
<p align="center">
  <img src="./assets/readme/settings.png" width="100%" alt="设置 · 外观">
</p>
<p align="center">
  <img src="./assets/readme/reading.png?v=2" width="100%" alt="阅读窗叠在维基百科页面上，白底与网页融为一体">
</p>

<p align="center"><sub>界面截图，书目为示例数据</sub></p>

## 下载

从 [Releases](https://github.com/Nnnnn-xx/LightRead/releases) 下载，两个包任选其一：

| 文件 | 说明 |
|---|---|
| `...-win-x64-standalone.exe` | 无需预装运行时，双击即可运行 |
| `...-win-x64-needs-dotnet10.exe` | 需要 [.NET 桌面运行时 10](https://dotnet.microsoft.com/download/dotnet/10.0) |

首次启动进入书架页：点「导入」添加本机 txt / epub；或在左下角「服务端」填入 Legado 地址并保存。

## 快速上手

| 操作 | 效果 |
|---|---|
| `Alt+H` | 总开关：关闭时隐藏窗口，唤起区与其余快捷键一并失效 |
| `Alt+M` | 唤起管理窗 |
| `M` | 开合阅读页菜单：书架 / 目录 / 设置 / 退出程序，以及拉取 / 上传进度 |
| 鼠标移开阅读窗 | 自动隐藏，原位保留唤起区 |
| 在唤起区内三击 | 唤回阅读窗 |
| 滚轮 | 翻页 |
| `←` / `→` | 上一页 / 下一页 |
| `↑` / `↓` | 上一章 / 下一章 |
| 阅读页左键 / 右键 | 下一页 / 上一页 |
| 按住拖动 | 移动阅读窗 |

`M` 与方向键仅在阅读页显示时占用。管理窗左侧栏在「书架 / 设置」间切换，底部可配置服务端或退出程序；设置页「外观」可开关窗口置顶与常显阅读页。

<p align="center">
  <img src="./assets/readme/flow.svg?v=2" width="100%" alt="显示、鼠标移开自动隐藏、原位三击唤回的三步示意">
</p>

## 功能

- **伪装**：无边框，配色与字体可配置，可与背景融为一体；带放大镜的全局取色器；隐藏后仅在原位保留唤起区，区外点击完全穿透。
- **阅读**：从 Legado 读取书架、目录与正文并写回进度；也可导入本机 txt / epub 离线阅读。阅读位置按「章节 + 章内字符偏移」保存，改字号、行距或窗口尺寸都不丢；支持目录搜索、可配置的页脚进度，以及 Ctrl + 滚轮改字号（默认关闭）。
- **管理**：书架与设置（常规 / 外观 / 快捷键 / 目录规则 / 同步），支持多套外观方案与浅色 / 深色 / 跟随系统主题；可勾选以管理员身份运行。

## 进度同步

阅读位置在本机与服务端各存一份，打开书籍时采用较新的一份。

设置页「同步」可为四个时机（唤出 / 隐藏 / 翻页 / 退出程序）分别指定动作：强制上传、强制拉取、比较时间、不操作；每项可勾选「受节流」（默认 15 秒）。阅读页菜单里的「拉取进度」「上传进度」可手动单向覆盖。

默认：唤出与隐藏比较时间，翻页与退出为上传。

## 数据与备份

设置写在 exe 同目录的 `config.json`，阅读记录写在 `progress.json`，两者均原子写入。迁移或备份时复制这两个文件与书库目录即可。

## 从源码构建

需要 .NET 10 SDK。

```powershell
dotnet run --project src/LightRead.App
dotnet build LightRead.sln
dotnet test LightRead.sln
```

构建可分发单文件：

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

## 许可

本项目以 [GPL-3.0](./LICENSE) 许可发布。

## 致谢

[gedoor/legado](https://github.com/gedoor/legado) —— 开源阅读项目。本项目的 Legado 服务端对接（书架、目录、正文、进度写回）依据它的接口与数据结构实现，感谢作者 gedoor 与所有贡献者。
