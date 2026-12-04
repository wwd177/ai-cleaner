# AI Cleaner for Windows v3.5.0

[简体中文](./README.md) | English

[![CI & Release](https://github.com/wwd177/ai-cleaner/actions/workflows/ci-release.yml/badge.svg)](https://github.com/wwd177/ai-cleaner/actions/workflows/ci-release.yml)
[![Latest Release](https://img.shields.io/github/v/release/wwd177/ai-cleaner)](https://github.com/wwd177/ai-cleaner/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-0284C7.svg)](#quick-start)
[![.NET 10](https://img.shields.io/badge/.NET-10%20WPF-2563EB.svg)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![License: MIT](https://img.shields.io/badge/License-MIT-0A7A4E.svg)](./LICENSE)

A native `.NET 10 + WPF` **Dual-Theme Liquid Glass (Glacier Light × Midnight Aurora Dark)** disk maintenance & space diagnostic utility for Windows 10 / 11 AI developers spanning **8 AI ecosystem & multi-drive zones**, featuring an **Interactive Squarified Treemap Space Radar**, **`Ctrl+K` Command Palette**, **Drag-and-Drop Read-Only Folder Analysis**, **Official CLI Command Copy Chips**, **Cleanup Trend Bar Chart**, **Transactional Settings Backup Import/Export**, **Cross-Zone Top-10 Overview**, **instant EN/ZH switching**, **controlled read-only community packs**, and **CLI JSON (`schemaVersion: 1.0`)**.

---

## How cleanup works in v3.5.0

- **The scan defines the file list.** Each plan records file identities, sizes, creation times and modification times. It expires after 15 minutes. Files added after the scan stay in place. Rescan after a policy change or expiry. A candidate becomes read-only if its manifest exceeds 5,000 entries or the scanner reaches its traversal limit.
- **Cache cleanup can permanently delete files.** After confirmation, the engine checks each file by handle on supported local fixed NTFS volumes. It skips hard-linked files, cloud placeholders, reparse points and entries whose identity it cannot verify. The desktop app asks for a second confirmation when planned permanent deletions exceed 2 GiB or 20,000 files.
- **Recycling works file by file.** Workspace, backup and temporary directory structures stay in place while Windows recycles the confirmed files individually. Protected Git repositories, credentials, databases, ComfyUI assets and Electron authentication data block recycling of the affected target. If Windows declines recycling or cannot confirm the result, that candidate stops. Earlier files may already be in the Recycle Bin. They remain restorable while the bin retains them.
- **Read the audit log for the outcome.** History tracks directly deleted bytes separately from confirmed recycled bytes. Recycled files continue to use disk space. Audit entries include the plan ID, separate scan and execution skip counts, and a bounded sample of processed paths. The PowerShell tools and weekly task call the same C# engine.

---

## Supported Zones & Safety Matrix

| Zone (`slug`) | Cleanable Targets | Read-Only Diagnostics and Protected Data |
| :--- | :--- | :--- |
| **Antigravity** (`antigravity`) | Updater leftovers, runtime caches, crash/client logs, stale brain artifacts, offline Electron/partition caches | `.gemini\antigravity\conversations`, `.gemini\antigravity\scratch` (default user projects & Git repos), `.gemini\config`, `.env`, auth storage, recent 72h sessions |
| **GPT / Codex** (`gpt-codex`) | Custom Codex cache root, validated workspace scratch & stale heavy dirs (Recycle Bin), weekly scheduled task | `%USERPROFILE%\.codex` & SQLite (O(1) telemetry only), MSIX package, `.codex` junctions, `runtimes` |
| **DeepSeek Harness** (`deepseek-harness`) | Updater leftovers, `.dsh\cache`, legacy backups, >14d attachments (Recycle Bin), offline caches | `.dsh\profiles`, `dsh-runtimes`, `skills` junctions, `sessions`, `.credentials.yaml`, auth storage |
| **Claude Code** (`claude-code`) | **None (Strict Read-Only, 0 deletable)** | `%USERPROFILE%\.claude` & `.claude.json` (`file-history`, `shell-snapshots`, `projects`, credentials) |
| **AI Toolchains** (`ai-toolchains`) | Expired `uv`, `pip`, `npm` and NuGet HTTP downloads, plus Go build caches | **Read-Only Radar**: `pnpm\store`, `ms-playwright`, `puppeteer`, `huggingface`, `modelscope`, `ollama`, `lm-studio` |
| **AI IDEs** (`ai-ides`) | Top-level offline Electron caches for Cursor / Windsurf / Trae (per-IDE process locked) | `User`, `state.vscdb`, `workspaceStorage`, extensions, `CachedExtensionVSIXs`, `.cursor`/`.codeium`/`.trae`, auth |
| **Local AI / VHDX** (`local-ai-ecosystem`) | **None (Strict Read-Only, 0 deletable)** | WSL2 / Docker `ext4.vhdx`, Cline / Roo Code / Continue, ComfyUI, controlled read-only community `packs/` |
| **C: & All Drives** (`system-drives`) | Hardcoded user-mode caches (`Temp`, `CrashDumps`, `WER`, `D3DSCache`, GPU shaders), Downloads installers & authorized marker-gated build outputs (excludes `bin`) | **Caution Alerts (0 Auto-Deletes)**: `WinSxS`, `Windows\Installer`, `ProgramData\Package Cache`, `Windows.old`, `hiberfil.sys`, `pagefile.sys`, `swapfile.sys`, redirected `%TEMP%` & unconfigured drives |

---

## Quick Start

### Option 1: Download Prebuilt Binary
Grab `AICleaner-win-x64.zip` and `SHA256SUMS.txt` from [GitHub Releases](https://github.com/wwd177/ai-cleaner/releases/latest) (requires Windows 10/11 x64 + [.NET 10 Windows Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)).

### Option 2: Build from Source
```powershell
dotnet publish .\src\AICleaner.csproj -c Release -r win-x64 --no-self-contained `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\publish
```

### CLI Read-Only Audit (`schemaVersion: 1.0`) & Self-Tests
```powershell
.\publish\AICleaner.exe --list-zones --json
.\publish\AICleaner.exe --dry-run --json
.\publish\AICleaner.exe --dry-run --json --zone local-ai-ecosystem
.\publish\AICleaner.exe --self-test .\selftest.txt
```

**Exit Codes & Precedence**: `0` = `ok` · `1` = runtime error · `2` = invalid arguments / unknown zone · `3` = degraded/aborted (`error > cancelled > partial > ok`).

---

## Contributing & License

See [CONTRIBUTING.md](./CONTRIBUTING.md), [skills/ai-cleaner/SKILL.md](./skills/ai-cleaner/SKILL.md), and [packs/README.md](./packs/README.md).
Licensed under the [MIT License](./LICENSE).
