<p align="center">
  <img src="assets/icon.png" width="140" alt="Xflasher">
</p>

<h1 align="center">Xflasher</h1>

<p align="center">原生 Windows 的 Minecraft Java 版启动器 · 用 C# / .NET 8 / WPF 写，不套网页壳</p>

<p align="center">
  <img src="https://img.shields.io/badge/license-GPL--3.0-4FC463" alt="license">
  <img src="https://img.shields.io/badge/platform-Windows%2010%2F11-4FC463" alt="platform">
  <img src="https://img.shields.io/badge/.NET-8.0-4FC463" alt="dotnet">
</p>

---

## 这是什么

Xflasher 是一个从零写的 Minecraft Java 版启动器。它不是把网页包一层壳，而是用 .NET 8 + WPF 编译出的**原生 Windows 程序**：单文件 exe，双击就用，不需要提前装 .NET 运行时。

它要做的事很简单：**你机器上没装 Java、没装游戏、没装模组，点一下就能玩。**

## 功能

**版本**
- 直接从 Mojang 官方 `version_manifest_v2.json` 拉版本清单，每次打开都是最新列表，正式版、快照、远古版本全在
- 一键安装：自动下载 client.jar、按 Windows 规则筛选库文件、解压 natives、下载完整资源文件，每个文件都做 SHA1 校验
- 每个版本独立实例目录，存档、模组、设置互不干扰

**Java 管理**
- 需要哪个 Java 就下哪个，8 / 16 / 17 / 21 / 25 全覆盖（Mojang 官方运行时清单 + Adoptium 兜底）
- 自动识别本机已装的 Java，也可以手动指定路径
- 内置版本映射：26.x → Java 25，1.20.5–1.21 → 21，1.18–1.20.4 → 17，1.16.5 及更早 → 8

**下载任务**
- 所有下载统一进队列：文件名、大小、已下载、百分比、实时速度、剩余状态
- 支持暂停、继续、断点续传，坏文件校验失败自动删除重下

**加载器**
- Fabric / Quilt：走官方 meta 接口，选版本一键装，profile JSON 落盘后自动下依赖
- Forge / NeoForge：调官方 installer，用装好的 Java 跑 `--installClient` 生成版本
- 装完自动出现在版本列表，和原版一样点启动

**模组**
- Modrinth 在线搜索，按当前版本和加载器自动筛选，安装时连带装必装前置
- 本地 jar 导入，一键启用 / 禁用 / 删除

**登录**
- 微软账户：设备码流程，在手机或网页输个码就登录，不经过第三方，不保存密码
- 外置登录：authlib-injector 兼容的皮肤站，启动时自动注入
- 离线登录：不需要正版账号，起名就能玩

**启动与排错**
- 按版本 JSON 拼完整 JVM 与游戏参数，支持继承链（Forge / Fabric / NeoForge 的 `inheritsFrom`）
- 启动历史：时间、版本、账号、耗时、退出码
- 崩溃日志分析：读 `latest.log` 与 `crash-reports`，直接给人话结论（内存不足、模组版本不对、驱动问题等）

**联机**
- 服务器地址簿，一键复制地址
- 局域网直连（房主开“对局域网开放”后填内网 IP:端口）

## 安装

到 [Releases](../../releases) 下载：

- `Xflasher-Setup-1.0.2.exe` —— 安装版，带开始菜单与桌面快捷方式
- `Xflasher-portable-1.0.2.zip` —— 免安装，解压双击 `Xflasher.exe`

数据目录：`%APPDATA%\.xflasher`（游戏、Java、模组、日志、配置都在这里，卸载不删档）

## 自己构建

需要 .NET 8 SDK 与 Windows（或设置 `EnableWindowsTargeting` 在别的系统上交叉编译）：

```powershell
dotnet publish Xflasher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

安装包用 Inno Setup：

```powershell
ISCC.exe installer.iss
```

云端构建见 `.github/workflows/build.yml`：push 到 main 自动出包，打 `v*` 标签自动发 Release。

## 技术说明

- 第三方库：**0 个**，只用 .NET 自带 `System.Text.Json`、`HttpClient`、`System.IO.Compression`
- 不复制任何其他启动器的源码
- 使用的公开接口：Mojang 版本清单 / Java 运行时清单、Adoptium API、Modrinth API、authlib-injector（运行时下载，独立进程注入，不编进本体）

## 许可证

[GPL-3.0](LICENSE) © 2026 MOUSTACHE Studios

Minecraft 是 Mojang Studios 的商标。本项目与 Mojang、Microsoft 无关联，不包含任何游戏本体文件。
