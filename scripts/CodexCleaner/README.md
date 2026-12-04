# CodexCleaner 维护脚本

从完整的 AI Cleaner 发行包运行这四个入口。保持 `AICleaner.exe` 与 `scripts` 目录同级。脚本调用同一份 C# 扫描、保护策略和内存清理计划，需要 Windows x64 和 .NET 10 Windows Desktop Runtime。

| 入口 | 用途 |
| --- | --- |
| 1-日常安全清理.cmd | 预览超期的 temp、pip 和 uv 缓存。填入 WorkspaceRoots 后也可预览指定工作区的临时目录。输入 y 后执行当前预览。 |
| 2-工作区瘦身体检.cmd | 按 WorkspaceRoots 显示可回收项目，按序号选择并确认。JSON 和 Markdown 默认写入 %LOCALAPPDATA%\AICleaner\reports。 |
| 3-离线清浏览器缓存.cmd | 在 ChatGPT 与 Codex 已退出时，预览 BrowserCacheRoot 或 DesktopLogsRoot 指定的目录。 |
| 4-管理每周自动清理.cmd | 检查、安装或卸载当前用户每周日 03:30 的超期临时文件清理任务。最低保留期为 7 天。 |

直接运行 `CodexCleaner.ps1` 默认预览。交互入口显示本次扫描得到的项目，确认时由同一个引擎进程执行。工作区模式的 `-Apply -RecyclePaths` 只接受本次计划内的路径。计划过期、策略改变或对象发生变化时需要重新预览。超过大批量直接删除门槛时须在 GUI 中再次确认。

脚本默认 temp 为 `%LOCALAPPDATA%\CodexCleaner\temp`，包缓存默认为当前用户的 pip 和 uv。工作区、离线浏览器和桌面日志的默认范围均为空。使用自定义根时，先在 GUI 的策略页登记，再通过脚本参数或同目录的 `config.json` 指定本次使用的路径。配置示例见 `config.example.json`。脚本的额外保护路径也生效。保留天数取引擎策略和命令参数中较严格的一项。

成功执行后可在 GUI 的清理历史核对直接释放量与回收站字节数。`-LogDir` 可额外保存一份结果，`-MaxLogFiles` 控制该目录对当前模式保留的结果文件数。指定 `-ReportDir` 可更改工作区报告输出位置。
