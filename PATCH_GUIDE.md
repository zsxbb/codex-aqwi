# Panduan Build, Update Game & Release (Patch Guide)

Dokumen ini menjelaskan cara kerja mekanisme auto-patch pada **Codex Client**, langkah penanganan saat **AdventureQuest Worlds: Infinity** mendapat update di Steam, serta kesiapan struktur proyek untuk **GitHub Actions** dan **in-app auto-update**.

---

## 1. Arsitektur Saat Ini

```mermaid
flowchart LR
    A[CodexClient.exe<br/>.NET 8 WPF] -->|1. Deploy 7 DLL &<br/>Patch Main.Start| B[Assembly-CSharp.dll]
    A -->|2. Launch -parentHWND<br/>& CODEX_PIPE| C[AQW Infinity.exe]
    B -->|Load| D[CodexClient.Core.dll<br/>.NET Standard 2.1]
    D <-->|Named Pipe IPC<br/>tab-delimited| A
```

* **`CodexClient`** menangani deteksi game (Steam Registry + `libraryfolders.vdf`), ekstraksi **seluruh 7 DLL embedded** (hanya menulis jika konten berbeda untuk menghemat tulis SSD), patching `Main.Start()`, embedding jendela game via `-parentHWND`, dan manajemen proses via Win32 Job Object.
* **`CodexClient.Core.dll`** menjalankan Harmony patches, `VoiceChatManager`, dan `CodexPipeServer` (aktif otomatis saat `CODEX_PIPE` tersedia).

---

## 2. Saat Game Mendapat Update di Steam

1. Pastikan game sudah tertutup setelah selesai update di Steam.
2. Buka **`CodexClient.exe`**.
3. `GamePatcher.EnsurePatched()` otomatis mendeteksi apakah `Assembly-CSharp.dll` sudah memiliki hook `CodexClient.Core`:
   * **Jika bersih (habis update):** backup lama `.bak` otomatis diperbarui dengan file game terbaru, lalu hook `Main.Start()` disuntikkan ulang.
   * **Jika sudah ter-patch:** proses patch dilewati sehingga startup tetap instan.
4. Jika ada perubahan signature/method di dalam game setelah update besar:
   * Periksa hasil compile `CodexClient.Core.csproj` terhadap `Assembly-CSharp.dll` terbaru.
   * Cocokkan target Harmony di `CodexClient.Core/CodexClient.Core.cs`:
     * `UIChatActions.SendChatMessage(string)` & `UpdateText(ResponseChat)`
     * `Combat.isTargetInRange(Entity, Entity, float, float)`
     * `ResponseResPlayer.Execute()`
     * `InputManager.IsPointerOverUI(Vector2)` & `WorldClickBlockedByUI()`
     * `TouchWalkController.BeginWalkAt(Vector2)` & `UpdateMouseWalk()`
     * `DragClickWalk.OnPointerDown/Up(PointerEventData)`
     * `ClickableWalk.OnMouseDown()` & `Targetable.OnMouseDown()`
   * Cocokkan target refleksi: `Combat.autoAttackController` dan `Player.EnableCollider(bool)`.

---

## 3. Rencana GitHub Actions & In-App Auto-Update

Struktur repositori sudah dirapikan agar siap diotomatisasi:

* **Build Artifacts tidak lagi di-commit** ke Git (diatur di `.gitignore`). Semua biner rilis (`CodexClient.exe`, zip rilis) sebaiknya dipublikasikan melalui **GitHub Releases**.
* **Urutan Build CI (`windows-latest`):**
  1. `dotnet build CodexClient.Core/CodexClient.Core.csproj -c Release`
  2. `dotnet publish CodexClient/CodexClient.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist`
  3. Upload `dist/CodexClient.exe` (beserta file versi/checksum jika diperlukan) ke GitHub Release saat push tag `v*`.
* **In-App Auto-Update Detection:**
  * Simpan versi aplikasi secara konsisten di `<Version>` pada `CodexClient/CodexClient.csproj` (saat ini `2.1.0`).
  * Saat startup, `CodexClient` cukup memanggil endpoint `https://api.github.com/repos/<owner>/<repo>/releases/latest`, membandingkan `tag_name` dengan versi assembly saat ini, lalu menampilkan notifikasi update bila versi baru tersedia.
* **Catatan CI untuk Referensi Unity:**
  * `CodexClient.Core.csproj` saat ini mereferensikan DLL game dari path Steam lokal. Untuk build penuh di GitHub Actions, sediakan referensi stub/managed DLL melalui artifact privat, GitHub Secrets, atau environment variable `$(GameManagedDir)`.

---

## 4. Rollback ke Game Asli

Jika ingin mengembalikan game ke kondisi polos:
* Gunakan menu **More → Restore Original Game DLL** di `CodexClient.exe`, atau
* Jalankan *Verify integrity of game files* melalui Steam.
