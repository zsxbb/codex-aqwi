# Changelog

All notable changes to **Codex Infinity** will be documented in this file.

## [0.3.1] - 2026-12-23
### Fixed
- Prevented WPF "Not Responding" freeze when clicking the client window during Unity startup/loading (`_gameReady` pipe guard + off-thread `SendMessageTimeout` responsiveness check).

### Added
- Indeterminate progress bar on the startup loading overlay for clearer feedback while the game launches.
- Automated `Codex-Infinity-vX.Y.Z-windows-x64.zip` package and formatted release notes in GitHub Actions workflow.
- Standardized `.github/workflows/workflows.md` release checklist and reusable prompt.

### Changed
- Translated all project documentation (`.md` files) to English.
- Updated repository license to **GNU General Public License v3.0 (GPL-3.0)**.

## [0.3.0] - 2026-12-23
### Added
- Standalone **Codex Client** (`CodexClient.exe`) with **iOS Dark Mode** toolbar and **SF Pro** font stack.
- Native Unity embedding via `-parentHWND` with debounced asynchronous resize and Win32 Job Object (`KILL_ON_JOB_CLOSE`) lifecycle management.
- Named Pipe IPC (`CodexPipeServer` ↔ `PipeClient`) connecting toolbar toggles, filters, and voice controls directly to `CodexClient.Core.dll`.
- In-app **GitHub Releases auto-updater** with **SHA-256 checksum verification** and automatic relaunch.
- GitHub Actions release workflow (`.github/workflows/release.yml`) generating `CodexClient.exe` and `CodexClient.exe.sha256`.
- Lightweight rotating log file (`%AppData%\CodexClient\codex.log`) and global crash handlers.
- Configurable MSBuild `$(GameManagedDir)` property for clean local and CI builds.

### Changed
- Renamed `AutoAttackTrainer` project and payload to **`CodexClient.Core`** (`CodexClientCore`) and solution to **`CodexClient.sln`**.
- Unified **Auto Attack** quick pill toggle to control Auto Target, Auto Attack, and Auto Skills together.
- Expanded toolbar and menu labels to full, unabbreviated names (`Infinite Range`, `Keep Cell on Death`, `Print Map Information in Chat`, `Open Developer Console`).
- Refined keyboard focus forwarding for typing and `Enter`/`Escape` inside both the embedded game window and popup input cards.

### Removed
- Removed per-character activation key system (`KeyGenerator/`).
- Removed legacy in-game IMGUI floating menu.
- Removed obsolete `api_endpoints.txt` and stale committed release archives.
