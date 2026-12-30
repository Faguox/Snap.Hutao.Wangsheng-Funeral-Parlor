# Changelog

All notable changes to **Snap.Hutao.Wangsheng Funeral Parlor** will be documented in this file.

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
