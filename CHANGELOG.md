# Changelog

All notable changes to **Codex Infinity** will be documented in this file.

## [0.3.2] - 2026-12-23
### Added
- Scrollable saved lists for **Monster/Boss Targets** (`Combat`) and **Drop/Item Filters** (`Loot`) with `Add`, per-item remove (`✕`), and `Clear All`.
- Compact startup splash window (`520×260`) displaying **`Initializing.. Please Wait..`** that auto-expands to the game window once ready.
- Single-file GitHub Release packaging (`Codex-Infinity-vX.Y.Z-windows-x64.zip` only) with ZIP extraction and SHA-256 verification inside `AutoUpdater`.
- Last-50-line rotating diagnostic log (`%AppData%\CodexClient\codex.log`) with UI freeze tracking.

### Changed
- Release builds are now **self-contained** (includes .NET 8 Desktop Runtime with single-file compression — no separate runtime install needed).
- Migrated Voice Chat transport from raw TCP/UDP port `3000` to single **WSS** WebSocket (`wss://voiceinfinity.sakib.my.id`, port `443` behind Cloudflare Proxy) with `room_peers`/`offline` handling and auto-reconnect backoff.
- Compacted **iOS Dark Mode** toolbar and popover dimensions (`38px` bar, `32×18` switches, `30px` inputs) and increased OFF-state pill toggle contrast (`#5C5C66` track with `#787884` border).
- Replaced WPF `<Popup>` with a single reused owned borderless `Window` (`Show()`/`Hide()`).
- Updated `.github/workflows/workflows.md` to focus strictly on update, deploy, and GitHub release steps.

### Fixed
- Eliminated startup click freeze ("Not Responding") via deferred `SetParent` embedding after Named Pipe connection and async `NotifyGameActive()` on `Window.Activated`.
- Eliminated taskbar/title bar focus flicker loop (`SetForegroundWindow` removed from `RestoreGameFocus` and `250ms` focus cooldown added).
- Fixed dropdown menu closing when clicking text inputs and restored native typing/copy-paste/`Enter`/`Escape` inside `Combat`, `Maid`, and `Loot`.
- Fixed in-game `Enter` key forwarding with `MapVirtualKey` scan codes and `WM_CHAR (0x0D)`.
- Fixed splash overlay being hidden by `WindowsFormsHost` airspace during startup (`GameHost` stays `Collapsed` until game attachment).
- Prevented menu/taskbar minimize flicker by reusing one `_menuWindow` and deferring `Hide()` on `Deactivated`.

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
