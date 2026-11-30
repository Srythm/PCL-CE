**简体中文** | [English](README-EN.md) | [繁體中文](README-ZH_TW.md)

# PCL CE · 个人分支

本仓库是 PCL Community Edition 的个人分支。此分支基于上游 Avalonia 版，并包含下方列出的 fork 定制。

[本分支下载](https://github.com/Srythm/PCL-CE/releases/latest) · [报告本分支问题](https://github.com/Srythm/PCL-CE/issues) · [上游社区版](https://github.com/PCL-Community/PCL-CE)

## 🧩 与上游的差异

| 改动 | 说明 |
|---|---|
| **移除下载功能的地区限制** | 上游地区策略 会按「系统时区 + 设备地区」拦截下载、补全、整合包安装、加载器安装等流程；本分支将判定入口改为恒行放行，拦截提示不再出现。`RegionPolicy` 本体与其单元测试保持原样。 |
| **实例信息显示累计游玩时长** | 实例总览页的「实例信息」在「启动次数」后新增「游玩时长」。计时随游戏进程启动开始，正常退出 / 崩溃 / 取消时结算，按实例累加到实例配置 `PlayTimeSeconds`，运行期间每 30 秒回写一次。展示为「不足 1 分钟 / N 分钟 / N 小时 M 分钟 / N 天 M 小时」。 |
| **自建房间联机** | 未配置上游大厅地址时，「工具 → 联机」默认使用 EasyTier 自建房间。参与者使用本地昵称和一次性房间码。 |

### 已知不可用

| 功能 | 原因 |
|---|---|
| **上游大厅 / Natayark 账户登录** | 依赖上游运营的服务器地址与 Natayark OAuth 客户端凭据。 |
| **CurseForge 官方 API** | 接口要求 `x-api-key`。本分支的发行包已内置一份自备密钥；自行构建时若未提供，则会回落到镜像源，模组搜索与列表走 `mod.mcimirror.top`，文件下载不受影响。 |
| **崩溃上报** | 未配置 Sentry DSN，仅影响遥测，不影响功能。 |

### 微软账户登录

微软登录使用编译期写入的 Entra 应用（client id），该应用已通过 Mojang 的 App ID 审核。
自行构建时必须提供自己的 client id，否则登录会直接抛 `Microsoft OAuth client id is not configured.`。

## 自建房间联机

自建模式首要验证平台为 Windows x64 和 ARM64。打开「工具 → 联机」并设置本地昵称。房主在 Minecraft Java 版中将存档开放到局域网，再选择世界或输入游戏端口创建房间。请私下向受邀玩家分享房间码，持有房间码的人可以尝试加入。访客在联机页粘贴房间码，连接后可从游戏的多人游戏列表加入，也可使用启动器提供的本地连接地址。

EasyTier 2.6.4 使用公共或自定义节点发现对方。可在联机设置中关闭内置公共节点，并为双方填写相同的自定义节点，例如 `tcp://node.example.com:11010`。多个地址用英文分号分隔。游戏流量需要双端建立直连。防火墙或 NAT 阻止直连时，加入将超时。 [EasyTier 2.6.4 实现](https://github.com/EasyTier/EasyTier/blob/v2.6.4/easytier/src/peers/peer_manager.rs#L1346-L1358)

配置了上游大厅地址的构建默认使用上游模式。要在该构建中使用自建房间，请在启动前设置 `PCL_LINK_MODE=self-hosted`。移除环境变量后重启可恢复构建的默认模式。自建模式使用本地昵称，并跳过上游大厅公告、Natayark 登录和联机遥测。

## 💻 支持平台

### Windows

| 版本 | 架构 | 支持情况 | 环境要求 |
|---|---|---|---|
| Windows 11 24H2 (E) / 25H2 或以上 | x64、ARM64 | ✅ 完整支持 | [.NET 10 Runtime](https://get.dot.net/10) |
| Windows 10 21H2 / 22H2 | x64、ARM64 | ✅ 完整支持 | [.NET 10 Runtime](https://get.dot.net/10) |
| Windows Server 2022 (20348) 或以上 | x64、ARM64 | ✅ 完整支持 | [.NET 10 Runtime](https://get.dot.net/10) |
| Windows 10 1607 (E) / 1809 (E) | x64 | ⚠️ 有限支持 | [.NET 10 Runtime](https://get.dot.net/10) |
| 其他 Windows 11 / 10 / Windows Server、Windows 8.x、7 或更低版本 | / | ❌ 不支持 | / |

<small>`(E)` 指 Enterprise LTSC / ESU / Server 版本。</small>

<small>位于官方支持周期内的 Windows Insider Preview 版本通常一并受到完整支持，但部分功能有时可能无法正常工作。遇到问题可以尝试提交 Issue。</small>

### Linux

| 发行版 | 架构 | 支持情况 | 环境要求 |
|---|---|---|---|
| 常见 glibc 桌面发行版<br>（Ubuntu 22.04 及以上、Fedora 43 及以上、Arch Linux 等） | x64 | ✅ 支持 | [.NET 10 Runtime](https://get.dot.net/10)、X11、Wayland 实验 |
| 同上 | ARM64 | ✅ 支持 | [.NET 10 Runtime](https://get.dot.net/10)、X11 |
| 其他 glibc 桌面发行版 | x64、ARM64 | ⚠️ 有限支持 | 需要 glibc 2.27 及以上，并能使用 X11 桌面 |
| Alpine 等 musl 发行版 | x64、ARM64 | ❌ 不支持 | 当前产物尚未在 musl 环境验证 |

<small>默认使用 X11。设置 `PCL_USE_WAYLAND=1` 可以尝试原生 Wayland。如果初始化失败，会自动回退到 X11。使用 Wayland 还需要安装 `libwayland-client` 和 `libxkbcommon`。</small>

### macOS

| 版本 | 架构 | 支持情况 | 环境要求 |
|---|---|---|---|
| macOS 15 Sequoia 或以上 | Apple Silicon (ARM64)、Intel (x64) | ✅ 支持 | [.NET 10 Runtime](https://get.dot.net/10) |
| macOS 12 Monterey ~ 14 Sonoma | Apple Silicon (ARM64)、Intel (x64) | ⚠️ 有限支持 | [.NET 10 Runtime](https://get.dot.net/10) |
| macOS 11 Big Sur 或更低版本 | / | ❌ 不支持 | / |

<small>最新的 macOS Beta 版通常一并受到完整支持，但部分功能有时可能无法正常工作。遇到问题可以尝试提交 Issue。</small>

**✅ 完整支持**：会尽量提供支持，但请先确保使用最新版本。

**⚠️ 有限支持**：这些平台通常可以运行，但无法保证所有功能正常。遇到问题时，社区会视情况协助。可能需要先升级到完整支持的平台才可以获得进一步支持。

**❌ 不支持**：这些平台基本无法正常使用，甚至可能无法启动。请升级系统后再运行 PCL CE。

**注**：
- 社区只为最新版本的启动器提供支持。
- 有些问题与系统环境有关。例如系统组件不完整时，仍需升级系统才能继续获得支持。
- 建议使用较新的操作系统，以获得更好的体验。
- 在不受支持的系统上仍可尝试运行，但可能遇到更多问题。

## 🔨 从源码构建

使用 .NET 11 SDK。以下命令生成 Windows x64 的 .NET 10 框架依赖发布目录。

~~~powershell
dotnet publish "PCL.Launcher/PCL.Launcher.csproj" -c Release -r win-x64 -p:Platform=x64 --no-self-contained -o dist/win-x64
~~~

Windows ARM64 使用 rid win-arm64 和属性 Platform=ARM64。发布目录包含程序和平台原生依赖，分发时请保留整个目录。
Linux 和 macOS 的 RID 与发布校验见仓库中的脚本 scripts/publish.sh。

## 🔒 许可证

- `PCL.Launcher/` 和 `PCL.Launcher.Core/` 使用 [自定义许可证](https://github.com/PCL-Community/PCL-CE/blob/dev/PCL.Launcher.Core/LICENCE)
- `其余所有目录` 使用 [Apache License 2.0](https://github.com/PCL-Community/PCL-CE/blob/dev/LICENSE)

## 🌟 统计数据
![Alt](https://repobeats.axiom.co/api/embed/3e46296e6e3a134991a783480fd2f62723bb0353.svg "Repobeats analytics image")

[![Star History Chart](https://api.star-history.com/chart?repos=PCL-Community/PCL-CE&type=date&legend=top-left&sealed_token=Ts-GaAXJ5nb9fJERusrXneo05pfZ83tMhReHJ98nmmlemBTqHS5Ozocdep1MTMdsX-6CRiQH9TqiS1Kk7SxjTfk02eUOxnm25oHff6TLLvrY7pGujOkU1IwjVFQLE-5GJYogutJAyI78jujBlOnpk3J2OKAY1PBhmkyUOzW1C1sdz5BzPbj2eBbJGvDx)](https://www.star-history.com/?repos=PCL-Community%2FPCL-CE&type=date&legend=top-left)

**此页浏览量**（总计 / 今日）：[![Hits](https://hits.zkitefly.eu.org/?tag=https://github.com/PCL-Community/PCL-CE)](https://hits.zkitefly.eu.org/?tag=https://github.com/PCL-Community/PCL-CE&web=true)
## ❤️ 贡献者

[![](https://contrib.rocks/image?repo=PCL-Community/PCL-CE)](https://github.com/PCL-Community/PCL-CE/graphs/contributors)
