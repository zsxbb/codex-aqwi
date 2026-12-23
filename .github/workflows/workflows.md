# Codex Infinity — Update, Deploy & GitHub Release Workflow

Standard checklist for every **Codex Infinity** version update, build verification, VPS deploy, GitHub Release, and GitHub Pages (`docs/`) update.

---

## 1. Pre-Release Update

1. **If AQW Infinity updated on Steam:**
   * Copy updated reference DLLs into `libs/` (especially `Assembly-CSharp.dll`).
2. **If voice signaling changed (`signaling.js`):**
   * Deploy the updated file to the VPS and restart PM2 (`pm2 restart codex-voice`).
   * Ensure `wss://voiceinfinity.sakib.my.id` responds cleanly.
3. **Sync the new version (`X.Y.Z`, SemVer) in:**
   * `CodexClient/CodexClient.csproj` → `<Version>X.Y.Z</Version>`
   * `CodexClient.Core/CodexClient.Core.csproj` → `<Version>X.Y.Z</Version>`
   * `CHANGELOG.md` → add `## [X.Y.Z] - YYYY-MM-DD`
   * `docs/index.html` → update fallback version strings (`vX.Y.Z`) and any changed feature/install notes.

---

## 2. Local Build Check (Before Push)

```powershell
Remove-Item "CodexClient.Core\Config.g.cs" -Force -ErrorAction SilentlyContinue
dotnet build CodexClient.Core\CodexClient.Core.csproj -c Release --nologo -v quiet
dotnet publish CodexClient\CodexClient.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -o Publish\CodexClient --nologo -v quiet
```

* Both commands must finish with **0 errors**.
* Never commit `bin/`, `obj/`, `*.log`, `Publish/*.exe`, `Publish/CodexClient/`, or `*-Assembly-CSharp/`.

---

## 3. GitHub Commit, Tag & Deploy

```powershell
git add -A
git commit -m "Release Codex Infinity vX.Y.Z"
git tag vX.Y.Z
git push origin main --tags
```

* Tag format must be **`vX.Y.Z`** and strictly higher than the previous release so the in-app updater detects it.
* To move/re-run an existing tag after a quick fix:
  ```powershell
  git tag -fa vX.Y.Z -m "Release Codex Infinity vX.Y.Z"
  git push origin main
  git push origin vX.Y.Z --force
  ```

---

## 4. Post-Push Verification (GitHub & Website)

1. **Actions tab:** Confirm **Release Codex Infinity** (`.github/workflows/release.yml`) completes green.
2. **Releases tab:** Confirm the release contains **only one downloadable asset**:
   * `Codex-Infinity-vX.Y.Z-windows-x64.zip` (self-contained; bundles `CodexClient.exe`, `CodexClient.exe.sha256`, and `README.txt`).
3. **In-app auto-update:** Confirm the release is public and marked **Latest** so clients detect it via `releases/latest`, verify SHA-256, swap `CodexClient.exe`, and relaunch.
4. **GitHub Pages (`docs/`):**
   * Served from branch `main`, folder `/docs` (with `docs/.nojekyll`).
   * Open `https://zsxbb.github.io/codex-aqwi/` (hard refresh `Ctrl+Shift+R`) and verify the latest version, download link, and download counter update cleanly.

---

## 5. GitHub Repository Requirements

* **Visibility:** Public (required for unauthenticated `releases/latest` checks and GitHub Pages).
* **Actions permissions:** `Settings → Actions → General → Workflow permissions → Read and write permissions`.
* **Pages source:** `Settings → Pages → Deploy from a branch → main / /docs`.
* **Secrets:** None required (`libs/` is stored in the repository).

---

## 6. Reusable Release Prompt

```text
Follow .github/workflows/workflows.md to release Codex Infinity vX.Y.Z.
1. Sync <Version> in CodexClient.csproj and CodexClient.Core.csproj, update CHANGELOG.md, and update fallback version/notes in docs/index.html if needed.
2. Verify clean builds of CodexClient.Core (without Config.g.cs) and CodexClient.exe with 0 errors.
3. Ensure no build outputs, logs, or *-Assembly-CSharp/ dumps are committed.
4. Commit and create tag vX.Y.Z locally (do not push unless asked), and provide the push command.
```
