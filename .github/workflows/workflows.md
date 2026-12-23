# Codex Infinity — Release & Development Workflow Standard

This document defines the standard checklist and reusable prompt to keep every **Codex Infinity** update consistent in naming, UI style, code quality, builds, and GitHub Actions releases.

---

## 1. Project Standards & Conventions

* **Product Name:** `Codex Infinity`
* **Core Structure:**
  * `CodexClient/` — WPF **iOS Dark Mode** desktop launcher and toolbar (.NET 8, **SF Pro** font stack).
  * `CodexClient.Core/` — In-game mod payload (.NET Standard 2.1, Harmony, `VoiceChatManager`, `CodexPipeServer`).
  * `libs/` — 8 minimal reference DLLs for zero-secret CI builds.
  * `.github/workflows/release.yml` — Automated GitHub Actions build and release workflow.
* **Versioning (SemVer):** `MAJOR.MINOR.PATCH` (starting at `0.3.0`).
  * Must stay synchronized across:
    * `CodexClient/CodexClient.csproj` (`<Version>`)
    * `CodexClient.Core/CodexClient.Core.csproj` (`<Version>`)
    * `CHANGELOG.md`
    * Git tag (`vX.Y.Z`)
* **Release Assets (generated automatically by GitHub Actions):**
  * `Codex-Infinity-vX.Y.Z-windows-x64.zip` (`CodexClient.exe` + `README.txt` + `CodexClient.exe.sha256`)
  * `CodexClient.exe` (used by the in-app auto-updater)
  * `CodexClient.exe.sha256` (used for SHA-256 integrity verification)
* **UI & UX Rules:**
  * Follow the **iOS Dark Mode** palette (Apple HIG: `#1C1C1E`, `#2C2C2E`, `#38383A`, green `#30D158`, yellow `#FFD60A`, red `#FF453A`).
  * **Never abbreviate feature names** (e.g., `Auto Attack`, `Infinite Range`, `Keep Cell on Death`, `Print Map Information in Chat`, `Open Developer Console`).
  * The top-right **Auto Attack** toggle controls *Auto Target + Auto Attack + Auto Skills* together.
  * Do not reintroduce per-username activation keys or the legacy in-game IMGUI overlay.
  * Preserve smooth keyboard focus (`Enter`/`Escape` forwarding), debounced async resize, and the Win32 Job Object lifecycle.

---

## 2. Release Checklist

1. If **AdventureQuest Worlds: Infinity** updated on Steam:
   * Copy the updated DLLs into `libs/` (especially `Assembly-CSharp.dll`).
   * Verify Harmony patches and reflection targets in `CodexClient.Core/CodexClientCore.cs`.
2. Bump `<Version>` in both `CodexClient/CodexClient.csproj` and `CodexClient.Core/CodexClient.Core.csproj`.
3. Update `CHANGELOG.md` with the new version summary.
4. Verify a clean local build (including when `Config.g.cs` does not exist yet):
   ```powershell
   Remove-Item "CodexClient.Core\Config.g.cs" -Force -ErrorAction SilentlyContinue
   dotnet build CodexClient.Core\CodexClient.Core.csproj -c Release --nologo -v quiet
   dotnet publish CodexClient\CodexClient.csproj -c Release -r win-x64 --no-self-contained `
     -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
     -o Publish\CodexClient --nologo -v quiet
   ```
5. Commit, tag `vX.Y.Z`, and push:
   ```powershell
   git add .
   git commit -m "Release Codex Infinity vX.Y.Z"
   git tag vX.Y.Z
   git push origin main --tags
   ```
6. Confirm the **Release Codex Infinity** workflow passes in **Actions** and publishes all 3 release assets under **Releases**.

---

## 3. Reusable AI Prompt (Copy-Paste)

```text
Follow the standards in .github/workflows/workflows.md.
Task: [describe the change, feature, bugfix, or version bump].

Mandatory rules:
1. Keep the CodexClient (WPF iOS Dark Mode, SF Pro font) + CodexClient.Core (Named Pipe IPC) architecture.
2. Never abbreviate feature names in the UI.
3. Do not reintroduce per-username activation keys or the legacy in-game IMGUI overlay.
4. Keep keyboard focus forwarding, Enter/Escape handling, debounced async resize, and Win32 Job Object intact.
5. Never commit bin/obj, build outputs, temp logs, or *-Assembly-CSharp/ dumps.
6. Verify clean builds of CodexClient.Core (even without Config.g.cs) and publish CodexClient.exe with 0 errors.
7. For new releases, sync <Version> in both .csproj files, update CHANGELOG.md, and provide the ready-to-run git commit + tag vX.Y.Z + push commands.
```
