# Codex Client — AdventureQuest Worlds: Infinity

**Codex Client** adalah launcher sekaligus toolbar client desktop bergaya **iOS Dark Mode** untuk **AdventureQuest Worlds: Infinity**. Cukup jalankan satu file portable **`CodexClient.exe`** — client otomatis mendeteksi folder game Steam, memasang payload trainer terbaru, mem-patch `Assembly-CSharp.dll` secara aman, dan menampilkan game tepat di bawah toolbar.

---

## Fitur Utama

### Toolbar Atas (Akses Cepat)
* **Auto Attack** — Satu toggle otomatis mengaktifkan *Auto Target*, *Auto Attack*, dan *Auto Skills*.
* **Infinite Range** — Menyerang target dari mana saja di dalam layar tanpa batas jarak.
* **Keep Cell on Death** — Respawn langsung di cell tempat Anda gugur.
* **Status Pill** — Menampilkan nama karakter & cell aktif secara real-time (`player • cell`).

### Menu Lanjutan
* **Combat** — Filter monster berdasarkan nama (`Filter by Monster Name`), *Clear Current Target*, *Auto Move to Target*, dan *Noclip*.
* **Maid** — Follow & assist pemain lain (*Enable Maid*, *Maid Active*, input *Master Username*).
* **Loot** — *Auto Loot*, pilihan mode (`None` / `Selected` / `All Drops`), dan filter nama item.
* **Voice** — In-game **WebRTC Voice Chat** berbasis Opus (`Concentus`) dengan tombol *Connect/Disconnect*, *Mute Microphone*, *Deafen Audio*, dan kontrol volume cepat.
* **More** — *Print Map Information in Chat*, *List Room Cells in Chat*, *Open Developer Console*, *Reset All Features*, *Open Game Folder*, *Re-Patch Game DLL*, dan *Restore Original Game DLL*.

### Kemudahan & Keamanan
* **Tanpa Key / Langsung Pakai** — Tidak ada lagi sistem aktivasi per karakter maupun menu IMGUI lama di dalam game.
* **Deteksi Steam Lintas Drive** — Otomatis memindai Registry Steam dan `libraryfolders.vdf`.
* **Backup Otomatis (`.bak`)** — Selalu menyimpan salinan bersih `Assembly-CSharp.dll` sebelum patching.
* **Sinkronisasi Penutupan** — Menggunakan Win32 Job Object (`KILL_ON_JOB_CLOSE`), sehingga game otomatis ikut tertutup saat `CodexClient.exe` ditutup.
* **Fokus Keyboard Halus** — Mendukung penuh mengetik & tombol `Enter` di dalam game maupun kolom input popup (`Escape` untuk menutup popup).

---

## Struktur Repositori

```text
├── CodexClient.Core/   # Payload mod (.NET Standard 2.1, Harmony, Voice Chat & Named Pipe IPC)
├── CodexClient/         # Desktop client WPF bergaya iOS Dark Mode (.NET 8 + Win32 host)
├── Patcher/             # CLI patcher standalone (.NET 8 + Mono.Cecil)
├── 0Harmony/            # Pustaka runtime patching Harmony
├── Publish/             # Folder aset rilis lokal (ikon & output build diabaikan oleh Git)
├── signaling.js         # Server signaling untuk fitur WebRTC Voice Chat
├── setup.iss            # Skrip Inno Setup (opsional / legacy installer)
└── PATCH_GUIDE.md       # Panduan build, update Steam patch & rencana CI/CD auto-update
```

---

## Cara Menggunakan (End-User)

### Persyaratan
* Windows 10/11 (64-bit)
* [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) *(jika menggunakan build framework-dependent)*
* Game **AdventureQuest Worlds: Infinity** terpasang di Steam

### Menjalankan
1. Pastikan game sedang **tertutup**.
2. Jalankan **`CodexClient.exe`**.
3. Client otomatis mem-patch game (bila belum/habis update Steam) dan menyematkan jendela game di bawah toolbar.
4. Gunakan toggle cepat di kanan atas atau buka dropdown menu di kiri atas.

### Mengembalikan Game ke Kondisi Asli
1. Tutup game.
2. Buka menu **More → Restore Original Game DLL** di `CodexClient.exe`.

---

## Build dari Source

```powershell
# 1. Build payload mod
dotnet build CodexClient.Core\CodexClient.Core.csproj -c Release --nologo -v quiet

# 2. Publish single-file CodexClient.exe
dotnet publish CodexClient\CodexClient.csproj -c Release -r win-x64 --no-self-contained `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -o Publish\CodexClient --nologo -v quiet
```

> Catatan: `CodexClient.csproj` meng-embed seluruh 7 DLL dependensi dari `CodexClient.Core\bin\Release\netstandard2.1\`, jadi pastikan langkah 1 dijalankan sebelum langkah 2.

---

## Disclaimer
* Proyek ini dibuat untuk tujuan edukasi, riset modifikasi Unity/.NET, dan hiburan komunitas.
* Gunakan fitur modifikasi secara bijak dan bertanggung jawab.
