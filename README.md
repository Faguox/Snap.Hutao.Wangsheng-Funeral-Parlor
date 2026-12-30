# Snap.Hutao.Wangsheng Funeral Parlor

> 基于 [Snap.Hutao.Remastered](https://github.com/SnapHutaoRemasteringProject/Snap.Hutao.Remastered) 精简重构的 Windows 本地优先轻量《原神》工具箱。
> 仅保留核心常用功能，**不连接任何第三方上游服务器**，核心数据存放在本机 SQLite，网络通信仅直连米哈游 / 米游社官方接口（及极少数未知新物品按需兜底的 UIGF 字典）。

---

## 核心功能

本工具箱只保留以下 4 个经过精简与实机验证的核心页面：

### 1. 首页与开始菜单主壳（HomePage）
- **轻量化导航外壳**：Win 键样式开始菜单侧栏与首页卡片布局，打开程序时窗口自动定位至当前活动屏幕的几何中心。
- **一站式状态概览**：本地优先快速渲染游戏运行状态、当前账号与今日签到状态、本地祈愿归档摘要，不阻塞冷启动。

### 2. 启动游戏与米游社账号（LaunchGamePage）
- **游戏启动与进程管理**：支持自动扫描或手动定位游戏路径、国服 / B服 / 国际服方案切换、多游戏账号检测与切换、启动参数配置（全屏、独占、分辨率等）；游戏运行时可直接一键结束游戏进程。
- **安装与更新管理**：查看本地游戏安装信息，支持基础的安装包获取与更新流程。
- **米游社扫码登录与真实签到**：
  - 支持米游社扫码登录，支持查看当前登录账号列表并切换启动/签到使用的账号；
  - 程序启动渲染完成后，若本地已保存米游社账号，会在后台静默校验账号有效性及今日签到状态（断网时平滑回退离线显示，不弹窗报错）；
  - 完整落实米游社每日签到（自动同步 `stoken` / `cookie_token`，遇风控支持内置页面完成验证）。

### 3. 祈愿记录（GachaLogPage）
- **原生 GWE 网页缓存抓取内核**：内置以原生 C# 实现的 `genshin-wish-export` 抓取逻辑，直接读取本地游戏 WebCache 链接并向米哈游官方祈愿 API 增量或全量拉取记录。
- **离线元数据 + 运行时自进化 + 官方图标自动缓存**：
  - 内置离线静态元数据（`WishMetadata_CHS.zip` / `WishMetadata_EN.zip`），不依赖任何第三方元数据服务器；
  - 后台自动通过米哈游 / HoYoLAB 官方公开养成计算器接口缓存缺失的角色与武器图标，并动态识别新版本上线的角色与武器写入本地增量叠加层（`MetadataOverlay\catalog_overlay.json`），即使暂未更新安装包也能正常显示新角色名称、星级、元素与官方图标；
  - **新卡池「歪不歪 / 大保底」兜底判定**：历史卡池精确匹配内嵌卡池表，超出内嵌时间表的未来新卡池自动基于内置常驻名单 + 个人常驻池记录自学习判定小保底歪与大保底；
  - **仓库离线包定期自动归档**：GitHub Actions 每 3 天直连米哈游 / HoYoLAB 官方公告与计算器接口，校验通过并跑完 Windows 全量单元测试后自动增量归档新角色/新卡池并发布新版 Release。
- **统计与数据导出**：多 UID 本地 SQLite 归档、角色/武器/常驻/集录/新手池保底与概率统计、卡池倒计时，支持 **UIGF 导入导出** 与 **Excel (`.xlsx`) 一键导出**。

### 4. 精简设置与内置浏览器（SettingPage）
- **基础偏好与外观**：保留完整多语言资源、主题与背景材质切换、关闭按钮与系统托盘行为、管理员提权与开机自启、桌面/启动快捷方式创建。
- **数据与缓存管理**：一键打开/迁移本地数据目录、用户数据备份、清理缓存与重复图片、UIGF 数据导入导出。
- **紧凑内置 WebView2**：米游社签到验证与相关页面在精简工具栏窗口内完成。

---

## 与上游版本的差异

相比完整的 `Snap.Hutao` / `Snap.Hutao.Remastered`，本精简版主动**物理移除**了以下模块以降低体积、减少后台驻留与外部依赖：

- **已移除全部第三方云与遥测组件**：胡桃云同步与胡桃通行证、公告/热更接口、Sentry 崩溃遥测、MirrorChyan 镜像更新、应用内自动更新。
- **已移除高风险注入与抓包组件**：Island 内存注入 / 帧率解锁、Yae 抓包与相关辅助。
- **已移除非核心重型页面与框架**：AI 助手、插件系统、Quartz 后台调度、深境螺旋、幻想真境剧诗、成就、角色面板、养成计算、百科 Wiki、每日便笺、实时活动、自定义壁纸/LiquidGlass 及 HLSL 着色器等。
- **已移除冗余首次引导步骤**：跳过无实际作用的引导页资源下载，安装后直接进入主界面。

---

## 网络请求透明说明

本项目坚持 **「本地优先、无第三方上游服务器、仅直连米哈游官方」** 原则：

| 类别 | 触发时机 | 目标域名 | 说明 |
| :--- | :--- | :--- | :--- |
| **冷启动界面渲染** | 打开软件 | 无网络请求 | 仅读取本机 SQLite、注册表/进程状态与内嵌离线元数据 |
| **官方祈愿图标与新角色发现** | 启动后 / 进入祈愿页后台自动（图标缺失、距上次目录检查满 24h、或发现未知新物品时） | `api-takumi.mihoyo.com` / `sg-public-api.hoyolab.com` 及米哈游官方静态图 CDN | 公开养成计算器列表接口，**无需登录或 Cookie**，同步缺失图标并发现新角色/武器写入本地叠加层 |
| **已保存账号与签到校验** | 启动渲染完成后后台自动（仅本地有账号时） | 米游社官方接口（`api-takumi.mihoyo.com` / `passport-api.mihoyo.com` 等） | 刷新本地已登录账号角色与今日签到状态；断网静默回退，不弹错误 |
| **登录 / 签到 / 祈愿刷新** | 用户手动点击 | 米游社 / 原神官方祈愿接口（`public-operation-hk4e.mihoyo.com` 等） | 仅响应用户主动操作 |
| **新物品 ID 兜底字典** | 仅当未知新物品不在离线元数据且官方 API 未返回 `item_id` 时 | `api.uigf.org` | 按需查询一次静态名称-ID 映射字典 |

**零连接承诺**：本软件不会连接 `snaphutaorp.org`、`hutaorp.org`、Sentry、MirrorChyan 或任何第三方图床/统计服务。

---

## 安装与快速开始

### 系统要求
- **操作系统**：Windows 10 (19041 / 2004 及以上) 或 Windows 11（仅支持 `x64`）
- **运行环境**：安装包内置独立运行环境，无需额外安装 .NET 桌面运行时；部分内置页面需 Microsoft Edge WebView2 Runtime（Windows 11 默认已安装）

### 安装步骤
1. 前往本仓库 [Releases](https://github.com/Faguox/Snap.Hutao.Wangsheng-Funeral-Parlor/releases) 下载最新版的 `Snap.Hutao.Wangsheng-Funeral-Parlor-*-Setup.exe`（可对照同目录 `SHA256SUMS.txt` 校验文件完整性）。
2. 双击运行安装程序并按提示完成安装。
   > **提示**：独立构建版本暂未配置商业代码签名证书。若 Windows Defender SmartScreen 弹出提示，请先核对 Release 提供的 SHA-256 哈希，再点击「更多信息」→「仍要运行」。

### 三步上手
1. **定位游戏与登录账号**：进入「启动游戏」定位 `YuanShen.exe` / `GenshinImpact.exe`；点击「登录米游社账号」扫码绑定，即可在首页或启动页直接签到与切换账号。
2. **刷新祈愿记录**：先在游戏内打开「祈愿 → 历史记录」并翻阅几页以生成本地网页缓存，随后切回本软件「祈愿记录」点击「刷新 → 从网页缓存刷新」。
3. **备份与导出**：可在「祈愿记录」一键导出 Excel (`.xlsx`)，或在「设置」中执行 UIGF 导入导出与本地数据备份。

---

## 本地数据与隔离说明

本软件与上游原版 Snap Hutao / Snap.Hutao.Remastered **完全隔离**，可安全共存、互不覆盖数据：

- **默认数据与缓存目录**：`%LOCALAPPDATA%\SnapHutao.WangshengFuneralParlor`（包含 SQLite 数据库 `Userdata.db`、图片缓存 `ImageCache`、WebView2 缓存与启动诊断日志）
- **自定义 URI 协议**：`hutao-wfp://`
- **应用标识（AUMID）**：`Faguox.SnapHutao.WangshengFuneralParlor`
- **卸载清理**：卸载程序时将弹出确认框，由你自主决定是否同时删除本地数据与缓存。

---

## 从源码构建与测试

需要 Windows x64 环境、**.NET 11 SDK** 与 **Inno Setup 6**：

```powershell
# 1. 恢复构建工具（Cake）
dotnet tool restore

# 2. 运行单元测试
dotnet test src/Snap.Hutao.Remastered/Snap.Hutao.Remastered.Test/Snap.Hutao.Remastered.Test.csproj -c Release -- RunConfiguration.TreatNoTestsAsError=true

# 3. 构建独立 Windows x64 安装包（输出至 publish/）
dotnet cake build-installer.cake --target=Build --configuration=Release --publishAot=false --publishReadyToRun=false --appVersion=1.0.0
```

---

## 开源协议与致谢

本项目基于 **[MIT License](LICENSE)** 开源。

- 原始上游项目：[DGP-Studio/Snap.Hutao](https://github.com/DGP-Studio/Snap.Hutao)（Copyright © 2022-2025 DGP Studio）
- 分叉来源项目：[SnapHutaoRemasteringProject/Snap.Hutao.Remastered](https://github.com/SnapHutaoRemasteringProject/Snap.Hutao.Remastered)（Copyright © 2026 Snap.HutaoRemasteringProject）
- 祈愿抓取思路参考：[biuuu/genshin-wish-export](https://github.com/biuuu/genshin-wish-export)
- 祈愿交换标准与字典：[UIGF-org](https://uigf.org/)

> **免责与版权声明**：《原神》（Genshin Impact）、米游社、HoYoLAB 及相关游戏角色、武器图标与数据版权均归上海米哈游网络科技股份有限公司（miHoYo / HoYoverse）所有。本项目为非营利开源辅助工具，与米哈游官方无任何隶属或合作关系。
