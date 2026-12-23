# Patch, Build & Release Guide

This guide explains how **Codex Infinity** automatically patches **AdventureQuest Worlds: Infinity**, what to do after a Steam game update, and how GitHub Actions releases work.

---

## 1. Architecture Overview

```mermaid
flowchart LR
    A[CodexClient.exe<br/>.NET 8 WPF] -->|1. Deploy 7 DLLs &<br/>Patch Main.Start| B[Assembly-CSharp.dll]
    A -->|2. Launch -parentHWND<br/>& CODEX_PIPE| C[AQW Infinity.exe]
    B -->|Load| D[CodexClient.Core.dll<br/>.NET Standard 2.1]
    D <-->|Named Pipe IPC<br/>tab-delimited| A
```

* **`CodexClient`** handles Steam detection (Registry + `libraryfolders.vdf`), extracting all **7 embedded DLLs** (skipping overwrites when unchanged to minimize SSD writes), patching `Main.Start()`, embedding Unity via `-parentHWND`, and enforcing synchronized shutdown via a Win32 Job Object.
* **`CodexClient.Core.dll`** hosts the Harmony patches, `VoiceChatManager`, and `CodexPipeServer` (automatically enabled when `CODEX_PIPE` is set).

---

## 2. Handling a Steam Game Update

1. Ensure the game is closed after Steam finishes updating.
2. Launch **`CodexClient.exe`**.
3. `GamePatcher.EnsurePatched()` automatically inspects `Assembly-CSharp.dll`:
   * **Clean (post-update):** refreshes `Assembly-CSharp.dll.bak` with the new game binary and re-applies the `Main.Start()` hook.
   * **Already patched:** skips patching for fast startup.
4. If a major game update changes internal method signatures:
   * Replace the updated DLLs inside `libs/` (especially `Assembly-CSharp.dll`).
   * Verify Harmony patch targets in `CodexClient.Core/CodexClientCore.cs`:
     * `UIChatActions.SendChatMessage(string)` & `UpdateText(ResponseChat)`
     * `Combat.isTargetInRange(Entity, Entity, float, float)`
     * `ResponseResPlayer.Execute()`
     * `InputManager.IsPointerOverUI(Vector2)` & `WorldClickBlockedByUI()`
     * `TouchWalkController.BeginWalkAt(Vector2)` & `UpdateMouseWalk()`
     * `DragClickWalk.OnPointerDown/Up(PointerEventData)`
     * `ClickableWalk.OnMouseDown()` & `Targetable.OnMouseDown()`
   * Verify reflection targets: `Combat.autoAttackController` and `Player.EnableCollider(bool)`.

---

## 3. Automated Releases & In-App Auto-Update

* **Build CI:** `.github/workflows/release.yml` runs on `windows-latest` whenever a `v*` tag is pushed (or via manual `workflow_dispatch`).
* **Reference DLLs:** Stored in `libs/` so CI builds work directly with zero secrets required. `CodexClient.Core.csproj` exposes `$(GameManagedDir)` defaulting to `$(MSBuildProjectDirectory)\..\libs`.
* **Generated Release Assets:**
  * `Codex-Infinity-vX.Y.Z-windows-x64.zip` (`CodexClient.exe` + `README.txt` + `CodexClient.exe.sha256`)
  * `CodexClient.exe` (standalone binary for in-app auto-updating)
  * `CodexClient.exe.sha256` (verified by `AutoUpdater.cs` before applying updates)
* **In-App Update Detection:** `CodexClient` queries `https://api.github.com/repos/zsxbb/codex-aqwi/releases/latest`, compares `tag_name` against `<Version>` in `CodexClient.csproj`, validates the SHA-256 checksum, swaps the executable, and relaunches cleanly.

---

## 4. Rollback to Original Game

* Use **More → Restore Original Game DLL** inside `CodexClient.exe`, or
* Run *Verify integrity of game files* in Steam.
