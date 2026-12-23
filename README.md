# Codex Infinity — AdventureQuest Worlds: Infinity

**Codex Infinity** is a standalone **iOS Dark Mode** desktop launcher and toolbar client for **AdventureQuest Worlds: Infinity**. Just run a single portable executable — **`CodexClient.exe`** — and it automatically locates your Steam installation, deploys the latest mod payload, patches `Assembly-CSharp.dll` safely, and embeds the game directly beneath the top toolbar.

---

## Features

### Top Toolbar (Quick Access)
* **Auto Attack** — Single pill toggle that enables *Auto Target*, *Auto Attack*, and *Auto Skills* together.
* **Infinite Range** — Attack targets from anywhere on screen without distance limits.
* **Keep Cell on Death** — Respawn right where you died instead of being sent back to `Enter/Spawn`.
* **Status Pill** — Displays your active character and current cell in real time (`player • cell`).
* **Auto-Update Badge** — A blue **`Update vX.Y.Z`** button appears automatically when a new GitHub Release is available.

### Advanced Menus
* **Combat** — *Filter by Monster Name*, *Clear Current Target*, *Auto Move to Target*, and *Noclip*.
* **Maid** — Follow and assist another player (*Enable Maid*, *Maid Active*, inline *Master Username*).
* **Loot** — *Auto Loot*, segmented mode selector (`None` / `Selected` / `All Drops`), and inline item name filter.
* **Voice** — Integrated **WebRTC Voice Chat** using the Opus codec (`Concentus`) with *Connect/Disconnect*, *Mute Microphone*, *Deafen Audio*, and quick volume presets.
* **More** — *Check for Updates*, *Print Map Information in Chat*, *List Room Cells in Chat*, *Open Developer Console*, *Reset All Features*, *Open Game Folder*, *Open Log File*, *Re-Patch Game DLL*, and *Restore Original Game DLL*.

### Convenience & Safety
* **No Key Required** — Zero per-username activation lock and no legacy in-game IMGUI overlay.
* **Multi-Drive Steam Detection** — Automatically scans the Steam Registry and `libraryfolders.vdf` across drives.
* **Automatic Backups (`.bak`)** — Always backs up a clean `Assembly-CSharp.dll` before patching.
* **Synchronized Lifecycle** — Uses a Win32 Job Object (`KILL_ON_JOB_CLOSE`) so the game exits automatically when `CodexClient.exe` closes.
* **Smooth Keyboard Focus** — Reliable typing, `Enter`, and `Escape` handling across both the embedded game and popup inputs.
* **Rotating Log & Crash Handling** — Writes diagnostics to `%AppData%\CodexClient\codex.log` (auto-rotated at 512 KB).

---

## Repository Structure

```text
├── .github/workflows/   # GitHub Actions release workflow & developer guidelines
├── CodexClient/         # WPF iOS Dark Mode desktop client (.NET 8 + Win32 host)
├── CodexClient.Core/    # In-game mod payload (.NET Standard 2.1, Harmony, Voice & Named Pipe IPC)
├── libs/                # Minimal reference DLLs for zero-secret CI builds
├── Patcher/             # Standalone CLI patcher (.NET 8 + Mono.Cecil)
├── 0Harmony/            # Harmony runtime patching library
├── Publish/             # Local release assets (build outputs ignored by Git)
├── signaling.js         # WebRTC signaling server for Voice Chat
├── setup.iss            # Legacy Inno Setup installer script (optional)
├── CHANGELOG.md         # Release history
├── PATCH_GUIDE.md       # Build, game-update, and CI/CD guide
└── SECURITY.md          # Security policy & update integrity notes
```

---

## Usage (End-User)

### Requirements
* Windows 10 / 11 (64-bit)
* **AdventureQuest Worlds: Infinity** installed via Steam
* *(No separate .NET runtime install required — release builds are self-contained.)*

### Quick Start
1. Make sure **AdventureQuest Worlds: Infinity** is closed.
2. Download and extract **`Codex-Infinity-vX.Y.Z-windows-x64.zip`** from [Releases](https://github.com/zsxbb/codex-aqwi/releases).
3. Run **`CodexClient.exe`**.
4. The client automatically patches the game (on first run or after a Steam update) and opens it beneath the toolbar.

### Restore Original Game
1. Close the game.
2. Open **More → Restore Original Game DLL** inside `CodexClient.exe`.

---

## Build from Source

```powershell
# 1. Build mod payload
dotnet build CodexClient.Core\CodexClient.Core.csproj -c Release --nologo -v quiet

# 2. Publish self-contained single-file CodexClient.exe
dotnet publish CodexClient\CodexClient.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -o Publish\CodexClient --nologo -v quiet
```

> Note: `CodexClient.csproj` embeds all 7 dependency DLLs from `CodexClient.Core\bin\Release\netstandard2.1\`, so always run step 1 before step 2.

---

## License & Disclaimer
* Licensed under the [GNU General Public License v3.0 (GPL-3.0)](LICENSE).
* Provided for educational purposes, Unity/.NET modding research, and community utility. Use responsibly.
