# AI Cleaner for Windows v3.3

[简体中文](./README.md) | English

[![CI & Release](https://github.com/wwd177/ai-cleaner/actions/workflows/ci-release.yml/badge.svg)](https://github.com/wwd177/ai-cleaner/actions/workflows/ci-release.yml)
[![Latest Release](https://img.shields.io/github/v/release/wwd177/ai-cleaner)](https://github.com/wwd177/ai-cleaner/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-0284C7.svg)](#quick-start)
[![.NET 10](https://img.shields.io/badge/.NET-10%20WPF-2563EB.svg)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![License: MIT](https://img.shields.io/badge/License-MIT-0A7A4E.svg)](./LICENSE)

A native `.NET 10 + WPF` **Dual-Theme Liquid Glass (Glacier Light × Midnight Aurora Dark)** disk maintenance & space diagnostic utility for Windows 10 / 11 AI developers spanning **7 AI ecosystem zones**, featuring an **Interactive Squarified Treemap Space Radar**, **`Ctrl+K` Command Palette**, **Drag-and-Drop Read-Only Folder Analysis**, **Official CLI Command Copy Chips**, **Cleanup Trend Bar Chart**, **Transactional Settings Backup Import/Export**, **Cross-Zone Top-10 Overview**, **instant EN/ZH switching**, **controlled read-only community packs**, and **CLI JSON (`schemaVersion: 1.0`)**.

---

## What's New in v3.3

- **Dual-Theme Liquid Glass (`Ctrl+T`)**: Instant zero-restart switching between **Glacier Light** and **Midnight Aurora Dark** powered by `DynamicResource` design tokens, 1px specular top highlights, and native Windows 11 DWM caption/border/corner synchronization across all windows and dialogs.
- **Interactive Squarified Treemap & Clickable Breadcrumbs**: Toggle between visual **Treemap** and **List View** inside Space Radar with zero redundant rescans, hover telemetry, double-click folder drill-down, and **drag-and-drop any local folder** directly onto the window (pre-validated to block UNC/network paths before filesystem access).
- **Global Command Palette (`Ctrl+K`)**: Keyboard-first fuzzy launcher for all 7 AI zones, parallel rescans, Space Radar, theme/language toggles, history trends, settings backups, and user-initiated GitHub release check (zero background telemetry).
- **2026 AI Developer Cache Expansion + Official CLI Copy Chips**:
  - **Claude Zone (Strict Read-Only)**: Audits **Claude Desktop `vm_bundles`** (often 10–20 GB), Electron caches, and `.local\share\claude\versions`.
  - **AI Toolchains Zone**: Adds expired `NuGet HTTP v3-cache` & `go-build` to safe green sweeps; adds read-only radar for **Bun**, **PyTorch**, **Cargo**, **Gradle**, **NuGet packages**, and **Go modcache** with one-click copy of official safe CLI commands (`pnpm store prune`, `bun pm cache rm`, `ollama list`, `hf cache delete`, `dotnet nuget locals all --clear`, `wsl --shutdown`).
- **History Space-Freed Trend Chart & Transactional Config Import/Export**: Visual bar chart of the last 12 cleanup runs plus fail-closed JSON settings backup export/import.
- **84 Built-In Self-Tests (`--self-test`)**: Verifies dual-theme/i18n parity, Squarified Treemap math, UNC drop guard, hostile config import rejection, executor gates, and 7-zone contracts.

---

## Supported Zones & Safety Matrix

| Zone (`slug`) | Cleanable Targets | Read-Only Radar & Engine Redlines (Never Touched) |
| :--- | :--- | :--- |
| **Antigravity** (`antigravity`) | Updater leftovers, runtime caches, crash/client logs, stale brain artifacts, offline Electron/partition caches | `.gemini\antigravity\conversations`, `.gemini\config`, `.env`, auth storage, recent 72h sessions |
| **GPT / Codex** (`gpt-codex`) | Custom Codex cache root, validated workspace scratch & stale heavy dirs (Recycle Bin), weekly scheduled task | `%USERPROFILE%\.codex` & SQLite (O(1) telemetry only), MSIX package, `.codex` junctions, `runtimes` |
| **DeepSeek Harness** (`deepseek-harness`) | Updater leftovers, `.dsh\cache`, legacy backups, >14d attachments (Recycle Bin), offline caches | `.dsh\profiles`, `dsh-runtimes`, `skills` junctions, `sessions`, `.credentials.yaml`, auth storage |
| **Claude Code** (`claude-code`) | **None (Strict Read-Only, 0 deletable)** | `%USERPROFILE%\.claude` & `.claude.json` (`file-history`, `shell-snapshots`, `projects`, credentials) |
| **AI Toolchains** (`ai-toolchains`) | Expired `uv` / `pip` / `npm` download caches only (skipping NTFS junctions) | **Read-Only Radar**: `pnpm\store`, `ms-playwright`, `puppeteer`, `huggingface`, `modelscope`, `ollama`, `lm-studio` |
| **AI IDEs** (`ai-ides`) | Top-level offline Electron caches for Cursor / Windsurf / Trae (per-IDE process locked) | `User`, `state.vscdb`, `workspaceStorage`, extensions, `CachedExtensionVSIXs`, `.cursor`/`.codeium`/`.trae`, auth |
| **Local AI / VHDX** (`local-ai-ecosystem`) | **None (Strict Read-Only, 0 deletable)** | WSL2 / Docker `ext4.vhdx`, Cline / Roo Code / Continue, ComfyUI, controlled read-only community `packs/` |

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
