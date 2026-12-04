# AI Cleaner for Windows v3.4.1

[简体中文](./README.md) | English

[![CI & Release](https://github.com/wwd177/ai-cleaner/actions/workflows/ci-release.yml/badge.svg)](https://github.com/wwd177/ai-cleaner/actions/workflows/ci-release.yml)
[![Latest Release](https://img.shields.io/github/v/release/wwd177/ai-cleaner)](https://github.com/wwd177/ai-cleaner/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-0284C7.svg)](#quick-start)
[![.NET 10](https://img.shields.io/badge/.NET-10%20WPF-2563EB.svg)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![License: MIT](https://img.shields.io/badge/License-MIT-0A7A4E.svg)](./LICENSE)

A native `.NET 10 + WPF` **Dual-Theme Liquid Glass (Glacier Light × Midnight Aurora Dark)** disk maintenance & space diagnostic utility for Windows 10 / 11 AI developers spanning **8 AI ecosystem & multi-drive zones**, featuring an **Interactive Squarified Treemap Space Radar**, **`Ctrl+K` Command Palette**, **Drag-and-Drop Read-Only Folder Analysis**, **Official CLI Command Copy Chips**, **Cleanup Trend Bar Chart**, **Transactional Settings Backup Import/Export**, **Cross-Zone Top-10 Overview**, **instant EN/ZH switching**, **controlled read-only community packs**, and **CLI JSON (`schemaVersion: 1.0`)**.

---

## What's New in v3.4 — System C: & Multi-Drive Smart Audit (8 Zones)

- **New 8th Zone: System C: & All Drives (`system-drives`)**: Inspired by `Winapp2`, `BleachBit`, `Roomy`, `Kondo`, and `dev-cleaner` safety principles, clearly distinguishing **Safe to Clean**, **Manual Recycle**, and **High-Risk Caution Alerts**:
  - **Green Safe Online**: Hardcoded trusted user-space caches only (`LocalAppData\Temp`, `CrashDumps`, `WER`, `D3DSCache`, NVIDIA/AMD/Intel GPU shader caches) with hard minimum retention floors and full junction checks — **never trusts redirected `%TEMP%` environment variables**.
  - **Yellow Manual Recycle Bin**: Shallow detection of old `.msi`/`.msix`/`.appx` installers and explicitly flagged large `.exe`/`.iso` files in real `Downloads` (never auto-recommended), plus cross-drive marker-gated build outputs (`node_modules`, `.next`, `target`, `obj` with `project.assets.json` — `bin` excluded) inside authorized workspaces; enforces `FOF_WANTNUKEWARNING` to prevent silent permanent-delete fallback.
  - **Orange-Red Caution Alerts (0 Auto-Deletes)**: Live low-space drive alerts, O(1) Win32 metadata probes for `hiberfil.sys` / `pagefile.sys` / `swapfile.sys`, and explicit OS caution items for `WinSxS`, `Windows\Installer`, `ProgramData\Package Cache`, `Windows.old`, `SoftwareDistribution\Download`, and `DeliveryOptimization` with one-click copy of official safe commands.
- **Interactive All-Drives Sidebar Health Panel**: Lists every local fixed drive (`C:`, `D:`, `E:`, `F:`...) with color-coded health bars — **click any drive row to open its read-only Squarified Treemap immediately**.
- **v3.4.1 Security Hardening**: Promotes `.gemini\antigravity\scratch` to a permanent hard-protected redline (never auto-deletes user projects/Git repos); fail-closed lock on corrupted `settings.json`; strict schema check blocks importing scan reports as settings backups; GUI single-instance + cross-process atomic partial saves; scrollable zero-truncation bilingual confirmation dialogs; separates permanent freed vs Recycle Bin monotonic totals; whole-directory recycle audits protected descendants & ComfyUI projects; PowerShell scripts enforce GUI whitelist & fail-closed guards; **104 sandbox-isolated built-in self-tests** (zero touch to real user settings or caches).

---

## Supported Zones & Safety Matrix

| Zone (`slug`) | Cleanable Targets | Read-Only Radar & Engine Redlines (Never Touched) |
| :--- | :--- | :--- |
| **Antigravity** (`antigravity`) | Updater leftovers, runtime caches, crash/client logs, stale brain artifacts, offline Electron/partition caches | `.gemini\antigravity\conversations`, `.gemini\antigravity\scratch` (default user projects & Git repos), `.gemini\config`, `.env`, auth storage, recent 72h sessions |
| **GPT / Codex** (`gpt-codex`) | Custom Codex cache root, validated workspace scratch & stale heavy dirs (Recycle Bin), weekly scheduled task | `%USERPROFILE%\.codex` & SQLite (O(1) telemetry only), MSIX package, `.codex` junctions, `runtimes` |
| **DeepSeek Harness** (`deepseek-harness`) | Updater leftovers, `.dsh\cache`, legacy backups, >14d attachments (Recycle Bin), offline caches | `.dsh\profiles`, `dsh-runtimes`, `skills` junctions, `sessions`, `.credentials.yaml`, auth storage |
| **Claude Code** (`claude-code`) | **None (Strict Read-Only, 0 deletable)** | `%USERPROFILE%\.claude` & `.claude.json` (`file-history`, `shell-snapshots`, `projects`, credentials) |
| **AI Toolchains** (`ai-toolchains`) | Expired `uv` / `pip` / `npm` download caches only (skipping NTFS junctions) | **Read-Only Radar**: `pnpm\store`, `ms-playwright`, `puppeteer`, `huggingface`, `modelscope`, `ollama`, `lm-studio` |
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
