# Changelog

All notable changes to **Snap.Hutao.Wangsheng Funeral Parlor** will be documented in this file.

## [1.1.2] - 2027-01-01

### 修复

- **修复紧凑网页窗口每次打开都强制居中、不记住上次位置与尺寸的问题**：
  - 收窄 [`XamlWindowController.RestoreWindowPlacement`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/UI/Windowing/XamlWindowController.cs) 的强制居中条件为仅限 [`MainWindow`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/UI/Xaml/View/Window/MainWindow.xaml.cs) 与 [`GuideWindow`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/UI/Xaml/View/Window/GuideWindow.xaml.cs)；[`CompactWebView2Window`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/UI/Xaml/View/Window/WebView2/CompactWebView2Window.xaml.cs) 等辅助窗口仅在首次从未打开过时居中一次，之后完全按原版逻辑原地原尺寸恢复（并经 [`WindowPlacementHelper.CalculateRestoredBounds`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/UI/Windowing/WindowPlacementHelper.cs) 做显示器工作区越界保护），关闭窗口时在异步卸载 XAML 前立即保存位置。
  - 修复非打包（Unpackaged）模式下 [`LocalSetting.FileSettingsStore`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Core/Setting/LocalSetting.cs) 重启后无法将 `settings.json` 中的 JSON 对象反序列化回 `Windows.Foundation.Rect` / `Point` / `Size` 导致跨重启丢失所有窗口位置与尺寸记忆的底层缺陷，并补齐 [`WindowPlacementHelperTest`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered.Test/RuntimeBehavior/WindowPlacementHelperTest.cs) 单元测试。
  - 修复自动发版工作流 [`.github/workflows/update-metadata.yml`](.github/workflows/update-metadata.yml) 中 `[regex]::Replace(..., 1)` 误将 `Package.appxmanifest` 的 `TargetDeviceFamily MinVersion` 一并改写的问题，并恢复 `MinVersion="10.0.19041.0"`。

## [1.1.1] - 2026-12-31

### 元数据自动更新

- 由 GitHub Actions 自动归档 7.3 版本下半 3 期官方祈愿卡池（`炽天的默想曲`、`北风的凯旋歌`、`神铸赋形`）至内嵌 `WishMetadata_CHS.zip` 与 `WishMetadata_EN.zip`。

## [1.1.0] - 2026-12-30

### 新增

- **祈愿元数据运行时自进化（无需更新软件即可识别新版本角色与武器）**：
  - 新增本地增量叠加层 [`OfficialMetadataOverlayStore`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Service/Metadata/Provider/Embedded/OfficialMetadataOverlay.cs)（持久化至 `MetadataOverlay\catalog_overlay.json`，支持原子写入与软件升级后自动淘汰已内嵌条目）。
  - [`OfficialWishIconSyncService`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Service/GachaLog/OfficialWishIconSyncService.cs) 在后台每 24 小时或祈愿页发现未知新物品时，直接通过米哈游 / HoYoLAB 公开养成计算器接口发现新增角色/武器，生成符合缓存规范的合成图标键（`UI_AvatarIcon_Id_{id}` / `UI_EquipIcon_Id_{id}`），立即缓存官方 CDN 图标并刷新 [`EmbeddedMetadataProvider`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Service/Metadata/Provider/Embedded/EmbeddedMetadataProvider.cs) 与 [`GachaLogViewModel`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/ViewModel/GachaLog/GachaLogViewModel.cs)。
- **新卡池小保底「歪 / 不歪」与大保底自动兜底**：
  - 新增 [`OfficialWishFallbackEvaluator`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Service/GachaLog/Factory/OfficialWishFallbackEvaluator.cs) 并接入 [`GachaStatisticsFactory`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Service/GachaLog/Factory/GachaStatisticsFactory.cs)：历史卡池继续精确匹配内嵌 `GachaEvent.json`；超出内嵌时间表的未来新卡池自动结合内置常驻名单与本账号常驻祈愿（200）自学习的常驻五星集合判定 `IsUp` 与后续大保底 `IsGuarantee`。
- **GitHub Actions 无人值守定期更新离线包与自动发布**：
  - 新增纯标准库脚本 [`scripts/update_wish_metadata.py`](scripts/update_wish_metadata.py) 及单元测试 [`scripts/test_update_wish_metadata.py`](scripts/test_update_wish_metadata.py)，定期直连米哈游 / HoYoLAB 官方计算器与游戏内公告接口，仅做 Append-Only 增量追加并执行严格结构与跨语言一致性校验。
  - 新增 [`.github/workflows/update-metadata.yml`](.github/workflows/update-metadata.yml)（每 3 天定时巡检 + 支持手动 `dry_run` 触发）并升级 [`.github/workflows/build-release.yml`](.github/workflows/build-release.yml) 为可复用发布流：检测到新角色/武器/卡池后，先跑完 Windows 全量 C# 单元测试，全部通过后自动递增版本号提交 `main`、打 Tag 并打包发布新版 Release。
- **测试覆盖**：新增 [`OfficialWishSelfEvolutionTest`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered.Test/RuntimeBehavior/OfficialWishSelfEvolutionTest.cs)，覆盖合成图标键契约、增量叠加层合并/淘汰/损坏恢复、兜底判歪逻辑及内嵌 `WishMetadata_CHS/EN.zip` 完整性校验。

## [1.0.2] - 2026-12-30

### 修复

- **根治祈愿官方角色与武器图标未触发下载**：修复 [`ImageCache.TryGetExistingFile`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Core/Caching/ImageCache.cs) 中 `cond ? bundled.File : null` 三元表达式因 `ValueFile` 存在 `implicit operator ValueFile(string?)` 隐式转换而始终返回非空 `Nullable<ValueFile>` 的 C# 类型推断陷阱，同时在 [`OfficialWishIconSyncService`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Service/GachaLog/OfficialWishIconSyncService.cs) 中增加 `HasValue` 双重校验与无条件扫描统计日志。

## [1.0.1] - 2026-12-30

### 修复

- **修复系统托盘图标创建失败（`COMException 0x80004005`）**：[`NotifyIconController`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/UI/Shell/NotifyIconController.cs) 改用独立 `HutaoRuntime.FamilyName`（`Faguox.SnapHutao.WangshengFuneralParlor`）派生托盘 GUID，彻底避免与旧测试版或上游 Snap Hutao 在 Windows Shell 注册表中的路径绑定冲突。
- **彻底修复祈愿界面角色与武器官方图标不显示**：
  - 在 [`ImageCacheDownloadOperation`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Core/Caching/ImageCacheDownloadOperation.cs) 中立即拦截 `snaphutaorp.org` / `hutaorp.org` 第三方静态域外发请求，消除缓存锁阻塞与无效重试，同时保留官方卡池 Banner 域名（如 `upload-bbs.mihoyo.com`）。
  - 固定 [`StaticResourcesEndpoints.Root`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Web/Endpoint/Hutao/StaticResourcesEndpoints.cs) 本地缓存键前缀，防止瞬时 TLS 回退导致写入与读取 SHA-1 键不一致。
  - 重构 [`OfficialWishIconSyncService`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Service/GachaLog/OfficialWishIconSyncService.cs) 为共享进行中任务 + 8 路并发优先下载角色图标，并新增 `IconsUpdated` 事件与启动诊断日志落盘；[`GachaLogViewModel`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/ViewModel/GachaLog/GachaLogViewModel.cs) 订阅该事件并在手动刷新祈愿后联动刷新页面。
  - 修复 [`CachedImage`](src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/UI/Xaml/Control/Image/CachedImage.cs) 首次加载失败清空图片时未重置 `sourceRequest` 导致后续无法重载的问题；为后台官方列表请求补齐 20 秒超时与静默错误处理。

## [1.0.0] - 2026-12-30

### 首个正式独立版本发布

- **独立产品标识与数据隔离**
  - 正式更名为 **Snap.Hutao.Wangsheng Funeral Parlor**，独立数据与缓存目录 `%LOCALAPPDATA%\SnapHutao.WangshengFuneralParlor`，协议 `hutao-wfp://`，AUMID `Faguox.SnapHutao.WangshengFuneralParlor`，与上游 Snap Hutao 完全隔离共存。
  - 安装包文件名规范化为 `Snap.Hutao.Wangsheng-Funeral-Parlor-1.0.0-Setup.exe`，支持独立安装、卸载及可选本地数据清理。
- **首页与窗口体验**
  - 全新 Win 键样式开始菜单外壳与精简首页（`HomePage`），整合游戏启动概览、祈愿统计摘要、当前米游社账号与每日签到状态。
  - 打开程序时自动定位至当前活动屏幕的几何中心，避免窗口偏左上角。
  - 修复窗口边缘鼠标悬停触发异常热键提示弹窗的问题。
- **游戏启动与米游社账号 / 每日签到**
  - 支持定位游戏路径（修复文件选择器卡死问题）、方案切换、多账号切换、启动参数配置及游戏运行时结束游戏进程。
  - 支持米游社扫码登录并实时查看/选择当前启动账号；程序启动后在后台自动静默校验已保存账号与今日签到状态（断网平滑回退离线状态）。
  - 落实真实生效的米游社每日签到流程，补齐 `stoken` / `cookie_token` 同步与风控处理。
- **祈愿记录与官方图标自动缓存**
  - 内置原生 C# 重写的 `genshin-wish-export`（GWE）抓取内核，通过本地游戏 WebCache 直连米哈游官方接口拉取祈愿记录，基于内嵌离线静态元数据解析，并在未知新物品缺失 `item_id` 时按需查询 `api.uigf.org` 补全。
  - 后台自动直连米哈游 / HoYoLAB 官方公开养成计算器接口下载缺失的祈愿角色与武器图标至本地 `ImageCache`，网格视图自动呈现官方图标（含官方 CDN 域名白名单与 PNG/WebP 文件头校验）。
  - 支持本地 SQLite 多 UID 归档、保底/概率统计、卡池倒计时、UIGF 导入导出及 Excel (`.xlsx`) 导出。
- **全面精简与工程质量**
  - 物理移除胡桃云、Sentry、MirrorChyan、自动更新、Island 注入、Yae 抓包、AI 助手、插件系统、Quartz 调度、非核心功能页及 LiquidGlass/HLSL 重型渲染特效，移除无用的引导页资源下载步骤。
  - 保留完整多语言资源、内置精简 WebView2 窗口及精简设置页。
  - 恢复并补齐单元测试套件（含祈愿解析、GWE 抓取内核、窗口定位、官方图标校验等），配置单一精简版 Windows CI 与 Tag 自动发布流程。
