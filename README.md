# AI 清理助手 (AI Cleaner for Windows) v3.5.0

简体中文 | [English](./README.en.md)

[![CI & Release](https://github.com/wwd177/ai-cleaner/actions/workflows/ci-release.yml/badge.svg)](https://github.com/wwd177/ai-cleaner/actions/workflows/ci-release.yml)
[![Latest Release](https://img.shields.io/github/v/release/wwd177/ai-cleaner)](https://github.com/wwd177/ai-cleaner/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-0284C7.svg)](#快速安装与构建)
[![.NET 10](https://img.shields.io/badge/.NET-10%20WPF-2563EB.svg)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![License: MIT](https://img.shields.io/badge/License-MIT-0A7A4E.svg)](./LICENSE)

面向 Windows 10 / 11 的原生 `.NET 10 + WPF` **双主题液态玻璃（冰蓝浅色 × 午夜极光深色）跨平台 AI 生态安全清理与空间诊断工具**，覆盖 **8 大 AI 生态与全盘专区**，集成 **交互式 Squarified Treemap 空间地图**、**`Ctrl+K` 全局快捷命令面板**、**拖拽目录即刻只读透视**、**官方安全维护命令一键复制**、**清理历史趋势柱状图**、**配置安全导入导出**、**跨区总览与 Top 10 空间大户**、**中英文实时无重启切换**、**受控只读社区诊断包**、**可选轻量系统托盘预警**、版本化 **CLI JSON 接口** 与 **Scoop / WinGet 分发清单**。

支持 Antigravity、GPT / Codex Desktop、DeepSeek Harness、Claude Code、常见 AI IDE、开发工具缓存与模型存储。扫描可查看占用、候选项及保护原因。执行前请核对每项的处理方式，缓存直接删除后无法通过 Windows 回收站还原。

---

## v3.5.0 的清理方式

- **扫描决定可处理的文件。** 每项计划记录文件身份、大小、创建及修改时间，有效期为 15 分钟。扫描后新增的文件留在原处。计划过期或清理策略改变时需要重新扫描。单个候选清单超过 5,000 个成员，或遍历达到检查上限，会转为只读。
- **缓存可以直接永久删除。** 确认后，引擎在支持的本地固定 NTFS 卷上逐个核验文件句柄。硬链接、云占位文件、联接和无法验证身份的成员会被跳过。GUI 中一次计划直接删除超过 2 GiB 或 20,000 个文件，需要额外确认。
- **回收站按文件处理。** 工作区、旧备份和临时目录保留目录结构，只将已确认的文件逐个交给 Windows 回收站。发现受保护的 Git 仓库、凭据、数据库、ComfyUI 或 Electron 登录数据时，会跳过对应回收目标。Windows 拒绝回收或未确认结果时，该候选停止，已处理的文件可能已在回收站。可恢复性取决于文件是否仍在回收站。
- **按日志核对结果。** 清理历史分别记录直接删除与已确认回收的字节数。移入回收站的文件仍占用磁盘。审计记录包含计划编号、扫描及执行阶段的跳过原因和有限数量的已处理路径样本。配套 PowerShell 命令和每周任务通过同一个 C# 引擎执行。

---

## 八个专区的扫描与清理范围

| 专区 (`slug`) | 可安全清理目标 | 只读雷达与清理保护范围 |
| :--- | :--- | :--- |
| **Antigravity 专区**<br>`antigravity` | 更新器残留、运行缓存、崩溃与客户端日志、超期会话产物、离线 Electron / 分区缓存 | `.gemini\antigravity\conversations` 主对话库、`.gemini\antigravity\scratch` 默认项目源码与 Git 工作区、`.gemini\config`、`.env`、登录态（`Network` / `Local Storage` / `IndexedDB` / `Service Worker\Database`）、72 小时内活跃会话 |
| **GPT / Codex 专区**<br>`gpt-codex` | 自定义 Codex 缓存目录（`temp` / `pip` / `npm` / `uv` / 离线 `browser-cache` & `desktop-logs`）、自定义工作区 `_tmp`/`__pycache__` 与超期大目录（回收站）、每周定时任务开关 | `%USERPROFILE%\.codex` 全目录及 SQLite（仅 O(1) 体积诊断）、`OpenAI.Codex` MSIX 包、`.codex` 全部 NTFS 联接与真实目标、`runtimes` |
| **DeepSeek Harness 专区**<br>`deepseek-harness` | 更新器残留、`.dsh\cache`、历史配置备份、超 14 天旧附件（回收站）、离线桌面与分区缓存 | `.dsh\profiles`（含插件联接）、`dsh-runtimes`、`skills` 联接、`sessions`、`.credentials.yaml` 与登录态 |
| **Claude Code 专区**<br>`claude-code` | **无（严格只读诊断专区，0 删除候选）** | `%USERPROFILE%\.claude` 全目录与 `.claude.json`（含 `file-history` 编辑回滚副本、`shell-snapshots`、`projects`、`settings.json` 及凭据） |
| **AI 工具链与模型雷达**<br>`ai-toolchains` | 超期的 `uv`、`pip`、`npm`、NuGet HTTP 下载缓存及 Go 编译缓存 | **只读雷达**：`pnpm\store`（硬链接）、`ms-playwright` / `puppeteer`、`huggingface` / `modelscope` / `ollama` / `lm-studio` |
| **AI IDE 专区**<br>`ai-ides` | 仅 Cursor / Windsurf / Trae **顶层**离线 Electron 缓存（按各自 IDE 进程独立加锁，退出后可清） | **硬保护 & 只读诊断**：`User` 设置、`globalStorage\state.vscdb`（O(1) 诊断）、`workspaceStorage`、扩展目录、`CachedExtensionVSIXs`、`.cursor`/`.codeium`/`.trae` 与登录态 |
| **本地生态 / VHDX 雷达**<br>`local-ai-ecosystem` | **无（严格只读诊断专区，0 删除候选）** | WSL2 / Docker `ext4.vhdx` 虚拟盘（附 `wsl --shutdown` + `Optimize-VHD` 官方压缩提示）、Cline / Roo Code / Continue、ComfyUI `models`/`output`、受控只读社区规则包 `packs/` |
| **C 盘与全盘智能体检**<br>`system-drives` | 绿区硬编码可信用户态缓存（`Temp` / `CrashDumps` / `WER` / `D3DSCache` / GPU 着色器）、黄区下载安装包与授权工作区 Marker-Gated 过期构建产物（排除 `bin`） | **高危警戒雷达（0 自动删除）**：`WinSxS`、`Windows\Installer`、`ProgramData\Package Cache`、`Windows.old`、`hiberfil.sys`、`pagefile.sys`、`swapfile.sys`、重定向 `%TEMP%` 与未授权数据盘 |

### 引擎级全局安全铁律
1. **执行器统一授权闸门**：`SafetyGuard.ExecuteCandidate` 在物理操作前独立复核 `(Zone, ActionType, Path)` 及经过 `ValidateCustomRootPath` 校验的自定义目录，拒绝一切跨区或未授权路径；永久硬保护系统目录、`.ssh`、`.gnupg`、`.aws`、`.kube`、`Documents`、`Desktop`。
2. **四级隔离 + 只读诊断标识**：绿区在线安全 · 黄区逐文件回收 · 蓝区离线按单产品进程加锁（清理中途重启自动中止） · 只读诊断雷达 / 红区双层拦截。
3. **全祖先链实时 ReparsePoint 校验 & 失败封闭**：扫描、删除及回收前均沿完整祖先链复核 `ReparsePoint` 并跳过符号链接/目录联接；路径不可验证时拒绝执行。
4. **隔离回归自检与 JSON 审计日志**：覆盖执行器越权反例、AI IDE 顶层缓存隔离、WSL2 VHDX 样本、恶意社区规则包拦截、双语键对齐与 CLI 混合状态契约。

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
# 查看全部 8 个专区与安装检测状态（JSON）
.\publish\AICleaner.exe --list-zones --json

# 扫描全部 8 个专区并输出结构化 JSON 体检报告
.\publish\AICleaner.exe --dry-run --json

# 仅扫描指定专区（antigravity / gpt-codex / deepseek-harness / claude-code / ai-toolchains / ai-ides / local-ai-ecosystem / system-drives）
.\publish\AICleaner.exe --dry-run --json --zone local-ai-ecosystem

# 运行内置回归自检并保存结果
.\publish\AICleaner.exe --self-test .\selftest.txt
```

**退出码与状态优先级**：`0` 正常（`ok`） · `1` 运行异常 · `2` 参数无效或未知专区 · `3` 降级/中断（优先级：`error > cancelled > partial > ok`）。
官方只读 Agent 技能定义见 [skills/ai-cleaner/SKILL.md](./skills/ai-cleaner/SKILL.md)；社区只读规则包说明见 [packs/README.md](./packs/README.md)；PowerShell 定时脚本见 [scripts/CodexCleaner/README.md](./scripts/CodexCleaner/README.md)。

---

## 参与贡献与许可协议

欢迎贡献只读社区诊断包、新专区提案与缺陷反馈，请先阅读 [CONTRIBUTING.md](./CONTRIBUTING.md)。
本项目采用 [MIT License](./LICENSE) 开源。
