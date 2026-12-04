# AI 清理助手 (AI Cleaner for Windows) v3.4.1

简体中文 | [English](./README.en.md)

[![CI & Release](https://github.com/wwd177/ai-cleaner/actions/workflows/ci-release.yml/badge.svg)](https://github.com/wwd177/ai-cleaner/actions/workflows/ci-release.yml)
[![Latest Release](https://img.shields.io/github/v/release/wwd177/ai-cleaner)](https://github.com/wwd177/ai-cleaner/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-0284C7.svg)](#快速安装与构建)
[![.NET 10](https://img.shields.io/badge/.NET-10%20WPF-2563EB.svg)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![License: MIT](https://img.shields.io/badge/License-MIT-0A7A4E.svg)](./LICENSE)

面向 Windows 10 / 11 的原生 `.NET 10 + WPF` **双主题液态玻璃（冰蓝浅色 × 午夜极光深色）跨平台 AI 生态安全清理与空间诊断工具**，覆盖 **8 大 AI 生态与全盘专区**，集成 **交互式 Squarified Treemap 空间地图**、**`Ctrl+K` 全局快捷命令面板**、**拖拽目录即刻只读透视**、**官方安全维护命令一键复制**、**清理历史趋势柱状图**、**配置安全导入导出**、**跨区总览与 Top 10 空间大户**、**中英文实时无重启切换**、**受控只读社区诊断包**、**可选轻量系统托盘预警**、版本化 **CLI JSON 接口** 与 **Scoop / WinGet 分发清单**。

专为重度使用 **Antigravity**、**GPT / Codex Desktop (ChatGPT)**、**DeepSeek Harness (DSH)**、**Claude Code**、**Cursor / Windsurf / Trae**、**WSL2 / Docker VHDX / ComfyUI / Cline** 以及 **uv / pip / npm / pnpm / Playwright / Hugging Face / Ollama** 的开发者设计：在**绝不关闭运行中桌面端、绝不误删会话/回滚副本/扩展/登录态/NTFS 目录联接**的前提下，精准洞察并安全释放磁盘空间。

---

## v3.4 旗舰体验：C 盘与全盘智能体检（8 专区）

- **全新第 8 专区：C 盘与全盘智能体检 (`system-drives`)**：借鉴 `Winapp2`、`BleachBit`、`Roomy`、`Kondo` 与 `dev-cleaner` 社区安全规则，智能区分 **「安全可清」「谨慎回收」「高危警戒（严禁手删）」**：
  - **绿区 · C 盘安全可清**：仅硬编码授权可信用户态可重建缓存（`AppData\Local\Temp`、`CrashDumps`、`WER` 错误报告、`D3DSCache`、NVIDIA/AMD/Intel GPU 着色器缓存），强制最短保留期、自动跳过占用锁与 NTFS 联接，**绝不信任被劫持/重定向的 `%TEMP%` 环境变量**。
  - **黄区 · 谨慎回收（回收站）**：浅层识别真实 `Downloads` 目录中超期 `.msi`/`.msix`/`.appx` 安装包与带警示标注的大型 `.exe`/`.iso` 文件（默认不自动推荐），以及已授权工作区跨盘 Marker-Gated 过期构建产物（`node_modules`/`.next`/`target`/`obj(含 project.assets.json)`，严格剔除 `bin`）；并启用 `FOF_WANTNUKEWARNING` 杜绝静默永久删除降级。
  - **警戒 · 系统高危雷达（橙红专属徽章 · 0 自动删除）**：实时监控全盘低剩余空间预警，以 O(1) Win32 元数据识别 `hiberfil.sys`、`pagefile.sys`、`swapfile.sys`，并精准警戒 `WinSxS`、`Windows\Installer`、`ProgramData\Package Cache`、`Windows.old`、`SoftwareDistribution\Download`、`DeliveryOptimization`，附带带权限与影响说明的官方安全维护命令一键复制。
- **侧边栏全盘实时健康看板**：动态呈现本机全部固定磁盘（`C:` / `D:` / `E:` / `F:`...）已用率与警戒状态，**单击任意盘符即刻弹出该盘的交互式 Squarified Treemap 空间地图**。
- **v3.4.1 安全加固**：将 `.gemini\antigravity\scratch` 升级为引擎级硬保护红区（绝不自动清理用户新建项目与 Git 仓库）；配置损坏时启用 Fail-Closed 保护锁定并禁止静默覆盖；导入备份拒绝误选扫描报告/日志；GUI 单实例保护与跨进程原子局部保存；可滚动零截断全量双语清理确认窗；拆解“直接释放”与“移入回收站”单调累计统计；整树回收深度复核受保护后代与 ComfyUI 工程；PowerShell 定时与清理脚本自动同步 GUI 白名单与 Fail-Closed 校验；内置 **104 项沙箱隔离回归自检**（零触碰真实用户配置与缓存）。

---

## 八大生态与全盘专区红线矩阵

| 专区 (`slug`) | 可安全清理目标 | 只读雷达 / 引擎硬红线保护（永不触碰） |
| :--- | :--- | :--- |
| **Antigravity 专区**<br>`antigravity` | 更新器残留、运行缓存、崩溃与客户端日志、超期会话产物、离线 Electron / 分区缓存 | `.gemini\antigravity\conversations` 主对话库、`.gemini\antigravity\scratch` 默认项目源码与 Git 工作区、`.gemini\config`、`.env`、登录态（`Network` / `Local Storage` / `IndexedDB` / `Service Worker\Database`）、72 小时内活跃会话 |
| **GPT / Codex 专区**<br>`gpt-codex` | 自定义 Codex 缓存目录（`temp` / `pip` / `npm` / `uv` / 离线 `browser-cache` & `desktop-logs`）、自定义工作区 `_tmp`/`__pycache__` 与超期大目录（回收站）、每周定时任务开关 | `%USERPROFILE%\.codex` 全目录及 SQLite（仅 O(1) 体积诊断）、`OpenAI.Codex` MSIX 包、`.codex` 全部 NTFS 联接与真实目标、`runtimes` |
| **DeepSeek Harness 专区**<br>`deepseek-harness` | 更新器残留、`.dsh\cache`、历史配置备份、超 14 天旧附件（回收站）、离线桌面与分区缓存 | `.dsh\profiles`（含插件联接）、`dsh-runtimes`、`skills` 联接、`sessions`、`.credentials.yaml` 与登录态 |
| **Claude Code 专区**<br>`claude-code` | **无（严格只读诊断专区，0 删除候选）** | `%USERPROFILE%\.claude` 全目录与 `.claude.json`（含 `file-history` 编辑回滚副本、`shell-snapshots`、`projects`、`settings.json` 及凭据） |
| **AI 工具链与模型雷达**<br>`ai-toolchains` | 仅 `uv` / `pip` / `npm` 超期纯下载缓存（绿区，跳过 NTFS 联接） | **只读雷达**：`pnpm\store`（硬链接）、`ms-playwright` / `puppeteer`、`huggingface` / `modelscope` / `ollama` / `lm-studio` |
| **AI IDE 专区**<br>`ai-ides` | 仅 Cursor / Windsurf / Trae **顶层**离线 Electron 缓存（按各自 IDE 进程独立加锁，退出后可清） | **硬保护 & 只读诊断**：`User` 设置、`globalStorage\state.vscdb`（O(1) 诊断）、`workspaceStorage`、扩展目录、`CachedExtensionVSIXs`、`.cursor`/`.codeium`/`.trae` 与登录态 |
| **本地生态 / VHDX 雷达**<br>`local-ai-ecosystem` | **无（严格只读诊断专区，0 删除候选）** | WSL2 / Docker `ext4.vhdx` 虚拟盘（附 `wsl --shutdown` + `Optimize-VHD` 官方压缩提示）、Cline / Roo Code / Continue、ComfyUI `models`/`output`、受控只读社区规则包 `packs/` |
| **C 盘与全盘智能体检**<br>`system-drives` | 绿区硬编码可信用户态缓存（`Temp` / `CrashDumps` / `WER` / `D3DSCache` / GPU 着色器）、黄区下载安装包与授权工作区 Marker-Gated 过期构建产物（排除 `bin`） | **高危警戒雷达（0 自动删除）**：`WinSxS`、`Windows\Installer`、`ProgramData\Package Cache`、`Windows.old`、`hiberfil.sys`、`pagefile.sys`、`swapfile.sys`、重定向 `%TEMP%` 与未授权数据盘 |

### 引擎级全局安全铁律
1. **执行器统一授权闸门**：`SafetyGuard.ExecuteCandidate` 在物理操作前独立复核 `(Zone, ActionType, Path)` 及经过 `ValidateCustomRootPath` 校验的自定义目录，拒绝一切跨区或未授权路径；永久硬保护系统目录、`.ssh`、`.gnupg`、`.aws`、`.kube`、`Documents`、`Desktop`。
2. **四级隔离 + 只读诊断标识**：绿区在线安全 · 黄区回收站可撤销 · 蓝区离线按单产品进程加锁（清理中途重启自动中止） · 只读诊断雷达 / 红区双层拦截。
3. **全祖先链实时 ReparsePoint 校验 & 失败封闭**：扫描、删除及回收前均沿完整祖先链复核 `ReparsePoint` 并跳过符号链接/目录联接；路径不可验证时拒绝执行。
4. **70+ 项内置回归自检与 JSON 审计日志**：覆盖执行器越权反例、AI IDE 顶层缓存隔离、WSL2 VHDX 样本、恶意社区规则包拦截、双语键对齐与 CLI 混合状态契约。

---

## 快速安装与构建

### 方式一：下载预编译版（推荐）
前往 [GitHub Releases](https://github.com/wwd177/ai-cleaner/releases/latest) 下载 `AICleaner-win-x64.zip` 与 `SHA256SUMS.txt`，解压后双击 `AICleaner.exe` 运行（需 Windows 10/11 x64 与 [.NET 10 Windows Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)）。

### 方式二：Scoop / WinGet 清单
仓库 [packaging/](./packaging/) 提供完整的 Scoop Manifest (`packaging/scoop/ai-cleaner.json`)、WinGet 1.6 多文件清单 (`packaging/winget/`) 以及版本校验和同步脚本 `packaging/Update-PackageManifests.ps1`。

### 方式三：从源码构建单文件程序
```powershell
dotnet publish .\src\AICleaner.csproj -c Release -r win-x64 --no-self-contained `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\publish
```

---

## CLI 只读体检 (`schemaVersion: 1.0`) 与 Agent Skill

```powershell
# 查看全部 7 个专区与安装检测状态（JSON）
.\publish\AICleaner.exe --list-zones --json

# 扫描全部 7 个专区并输出结构化 JSON 体检报告
.\publish\AICleaner.exe --dry-run --json

# 仅扫描指定专区（antigravity / gpt-codex / deepseek-harness / claude-code / ai-toolchains / ai-ides / local-ai-ecosystem）
.\publish\AICleaner.exe --dry-run --json --zone local-ai-ecosystem

# 运行全部隔离安全回归自检（不触碰真实用户文件）
.\publish\AICleaner.exe --self-test .\selftest.txt
```

**退出码与状态优先级**：`0` 正常（`ok`） · `1` 运行异常 · `2` 参数无效或未知专区 · `3` 降级/中断（优先级：`error > cancelled > partial > ok`）。
官方只读 Agent 技能定义见 [skills/ai-cleaner/SKILL.md](./skills/ai-cleaner/SKILL.md)；社区只读规则包说明见 [packs/README.md](./packs/README.md)；PowerShell 定时脚本见 [scripts/CodexCleaner/README.md](./scripts/CodexCleaner/README.md)。

---

## 参与贡献与许可协议

欢迎贡献只读社区诊断包、新专区提案与缺陷反馈，请先阅读 [CONTRIBUTING.md](./CONTRIBUTING.md)。
本项目采用 [MIT License](./LICENSE) 开源。
