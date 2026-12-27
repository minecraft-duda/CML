# CML · Cat Minecraft Launcher

一个基于 .NET 10 + WPF 的 Minecraft 启动器。界面采用「深空玻璃」风格（深空蓝黑底 + 极光光斑 + 玻璃卡片），面向 Windows 10 / 11。

![主界面](capture-main.png)

> CML 是第三方启动器，与 Mojang Studios / Microsoft 无隶属关系，不分发任何游戏文件。

## 功能特性

### 首页仪表盘与资讯
- 启动卡：当前实例、加载器标签、一键开始游戏与快捷入口（选择版本 / 版本设置 / 管理实例）
- 数据概览：游戏实例、已装 Mod、存档数量、游戏目录占用（后台异步统计）
- Minecraft 新闻：来自 minecraft.net 官方内容源，带配图、分类与日期；本地缓存，离线可读
- 资讯页：全部新闻列表，支持关键词搜索（标题 / 摘要 / 分类 / 日期，空格分词）与 Java 版 / 基岩版 / 地下城筛选；点击任意一条在启动器内置网页窗口（WebView2）中打开
- 日历：月历视图，自动标记 Minecraft 版本发布日（圆点 + 悬浮提示），点击日期查看当天发布的版本
- 最新版本：最新正式版与最新快照及发布日期，一键前往下载页
- 每日小贴士：每天轮换一条 Minecraft 实用小知识

### 游戏安装
- 原版 Minecraft 一键下载安装，多下载源自动回退
- Fabric、Forge、OptiFine 加载器安装（NeoForge 因无法直接使用API下载，请前往官网手动安装）
- Java 自动检测；缺失时按需要的大版本自动下载 Mojang 官方运行时
- 所有下载走多镜像候选 + SHA1 校验，失败自动重试

### 实例管理
- 多实例共存，版本隔离（每个实例的 mods / saves / config 独立）
- 修改已安装实例的加载器（原版 / Fabric / Forge / OptiFine 任意互转，保留 mods 与存档）
- 实例重命名（同步目录名、json id、主 jar 文件名）
- 删除实例（带确认，游戏运行中禁止操作）
- 实例 Mod 列表：内置图标、版本号、作者、加载器、描述，支持 SHA1 反查 Modrinth 查看在线信息与更新

### 登录与启动
- 离线登录（标准 OfflinePlayer UUID 计算）
- 微软正版登录：浏览器授权回调粘贴 + 设备码两种方式，无需自行申请 ClientId
- 启动参数完整支持（rules 过滤、natives 解压、内存与窗口尺寸、新旧版参数格式）
- 调试模式：实时日志控制台；关闭时后台文件日志依然完整记录

### 资源下载
- Mod / 资源包 / 整合包 / 光影 浏览与下载（Modrinth）
- 按游戏版本 + 加载器二级筛选，列表按发布时间倒序
- 整合包（.mrpack / .zip）支持拖拽导入
- 光影分类固定 OptiFine → Iris
- 全局下载任务悬浮窗，逐任务进度与取消

### 工具箱
- 服务器状态查询（Minecraft Server List Ping：MOTD、版本、在线人数、延迟、图标）
- 玩家查询（UUID 格式、正版 / 离线判定、官方皮肤渲染的 3D 头颅头像，可导出 PNG）
- 实例存档备份（打包 saves 到游戏目录 backups）

### 其他
- 存储页：分类占用统计与缓存清理
- 多套深色背景主题（极光青 / 樱粉夜色 / 薄荷深林 / 紫夜微光 / 落日熔金），窗口尺寸记忆
- 单实例运行：重复打开会激活已有窗口
- 统一提示条通知（信息 / 成功 / 警告 / 错误），错误条可点击查看详情

## 系统要求

| 项目 | 要求 |
| --- | --- |
| 操作系统 | Windows 10 / 11（x64） |
| 运行时 | .NET 10 Desktop Runtime（自包含发布则无需安装） |
| 构建环境 | .NET 10 SDK |
| 内置网页窗口 | Microsoft Edge WebView2 Runtime（Windows 11 自带；缺失时仍可在系统浏览器打开） |

## 构建与运行

```bash
# 编译
dotnet build CML.slnx

# 直接运行
dotnet run --project src/CML.Wpf

# 发布（自包含，目标机器无需安装 .NET）
dotnet publish src/CML.Wpf/CML.Wpf.csproj -c Release -r win-x64 --self-contained true
```

也可直接双击 `build.bat`（编译）或 `build-Release.bat`（发布）。

可选单文件发布：

```bash
dotnet publish src/CML.Wpf/CML.Wpf.csproj -c Release -r win-x64 --self-contained true ^
  /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true
```

## 目录结构

```
CML/
├─ CML.slnx                解决方案（.NET 10 新格式）
├─ build.bat               编译脚本
├─ build-Release.bat       发布脚本
└─ src/
   ├─ CML.Core/            核心库（net10.0，无 UI 依赖）
   │  ├─ Auth/             微软登录、账户模型
   │  ├─ Common/           配置、路径、日志
   │  ├─ Minecraft/        版本清单、各加载器安装、库解析、启动器
   │  ├─ Mods/             Modrinth API、整合包安装、Mod 元数据扫描
   │  └─ Net/              下载器、镜像、服务器状态查询
   └─ CML.Wpf/             界面层（net10.0-windows，WPF）
      ├─ Pages/            启动 / 实例 / 下载 / 资源 / 工具箱 / 存储 / 设置 / 关于
      └─ Theme/            设计令牌、控件样式、背景主题
```

## 数据与目录说明

| 内容 | 位置 |
| --- | --- |
| 配置 | `%APPDATA%\CML\config.json` |
| 账号 | `%APPDATA%\CML\accounts.json` |
| 日志 | `%APPDATA%\CML\logs\日期.log` |
| 临时文件 | `%TEMP%\CML` |
| 游戏目录 | 启动器所在目录下的 `.minecraft`（可在设置页更改） |
| 实例 | `<游戏目录>\versions\<实例名>` |
| 存档备份 | `<游戏目录>\backups` |

## 数据来源与致谢

- 版本清单与资源：Mojang 官方（launchermeta / piston-data / libraries）
- 国内加速镜像：[BMCLAPI](https://bmclapidoc.bangbang93.com/)（bmclapi2.bangbang93.com）
- Mod 平台：[Modrinth](https://modrinth.com/)，国内镜像 [MCIM](https://mod.mcimirror.top/)（mod.mcimirror.top）
- 界面设计思路借鉴：[PCL2](https://github.com/Hex-Dragon/PCL2)（Plain Craft Launcher），致谢其开源贡献

## 制作人员

- 杜达：开发者
- clean：界面 UI 设计与个性化主题

## 免责声明

- Minecraft 版权归 Mojang Studios / Microsoft 所有，CML 与之无隶属关系。
- 本程序完全免费，不分发任何游戏本体文件，仅按官方清单下载资源。
- 本程序使用 AI 辅助开发，源代码仅供学习借鉴。

## 反馈

遇到问题时请附上 `%APPDATA%\CML\logs` 下对应日期的日志文件，便于定位。
