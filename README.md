<div align="center">
  <img src="src/UI/logo.svg" alt="AetherSave Logo" width="110" />
  <h1>AetherSave Studio</h1>
  <p><strong>Universal Multi-Engine Save Editor &bull; Win64 Live Memory Trainer &bull; Time-Machine Save Guard</strong></p>
  <p>
    <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20(x64)-00F0FF?style=for-the-badge" alt="Platform" />
    <img src="https://img.shields.io/badge/Zero%20Dependencies-~86KB%20Native%20EXE-8B5CF6?style=for-the-badge" alt="Native EXE" />
    <img src="https://img.shields.io/badge/Anti--Cheat%20Shield-Offline%20%26%20Single--Player%20Only-10B981?style=for-the-badge" alt="Ethical Shield" />
    <img src="https://img.shields.io/badge/License-MIT-F59E0B?style=for-the-badge" alt="License" />
  </p>
</div>

---

## Why AetherSave?

Traditional save editors only display raw JSON trees and fail completely on **checksum-protected binary saves** (like *Attack on Titan 2*) or **AES-encrypted Unity saves** (like *R.E.P.O.*). Meanwhile, standalone game trainers break on every game patch and lack save-file editing or permadeath protection.

**AetherSave Studio** combines **three engines into one ~86 KB zero-dependency Windows `.exe`** with a modern Obsidian Glassmorphism UI:

1. **Multi-Engine Universal Save Editor** — Unpacks, classifies, edits, and losslessly repacks saves across thousands of Unity, Unreal Engine 4/5, RPG Maker, Godot, and indie games.
2. **1-Click Gallery, CG & Scene Replay Unlocker (`v1.2+`)** — Automatically unlocks Title-Screen CG Galleries, Memory/Recollection Rooms, and Scene Replays across **Ren'Py (6/7/8)**, **RPG Maker MV & MZ (`global.rpgsave` + switches)**, **TyranoScript (`*_sf.sav`)**, **Unity Windows Registry (`PlayerPrefs`)**, and any loaded save file!
3. **Smart Auto-Trainer Cards** — Automatically detects gamer stats (`Gold`, `Haul`, `Health`, `Stamina`, `Level`, `ODM Gas`, `Blades`, `Upgrades`) and turns them into 1-click `[MAX]` and `[+Boost]` trainer cards.
4. **Win64 Live Process Memory Trainer (`F1`–`F8`)** — High-speed `VirtualQueryEx` + `Read/WriteProcessMemory` scanner, AOB wildcard pattern matcher, and 50ms value freezer with global in-game hotkeys and audio cues.
5. **Time-Machine Permadeath & Checksum Guard (`F5` / `F9`)** — Instant SHA-256 verified directory/file snapshots. Press `F5` inside any roguelike or permadeath game to Quick-Save, and `F9` to Rewind Time.

---

## Supported Game Engines & Formats

| Engine / Format | Extensions | Capabilities | Example Games |
| :--- | :--- | :--- | :--- |
| **Unity Easy Save 3** | `.es3` | Plain JSON, GZip, **AES-128-CBC (`PBKDF2-HMAC-SHA1`, 100 iter)** auto-decrypt/re-encrypt + **Unity Game Folder ES3 Key Auto-Extractor** | *R.E.P.O.*, hundreds of Unity indie hits |
| **Unreal Engine 4 & 5** | `.sav` (`GVAS`) | Binary `GVAS` property parser (`IntProperty`, `FloatProperty`, `DoubleProperty`, `BoolProperty`, `Int64Property`) + **surgical in-place binary patching** | UE4 / UE5 single-player & solo games |
| **RPG Maker MV & MZ** | `.rpgsave`, `.rmmzsave` | Built-in **LZ-String Base64** codec & JSON tree editor | 1,000+ RPG Maker JRPGs |
| **Godot / Indie Web** | `.json`, `.save` | Plain JSON, GZip-JSON, Base64-JSON | Indie roguelikes & sims |
| **Config & Prefs** | `.ini`, `.cfg`, `.xml` | Section-preserving INI & XML / Unity `PlayerPrefs` | Classic & indie PC games |
| **Zero-Code Binary Plugins** | `.bin`, `.dat` | Declarative `profiles/*.json` fixed-offset binary schemas + Raw Hex Int32 inspector | Custom console ports & proprietary formats |
| **Checksummed Games** | *Live RAM* | Live Win64 Memory Scanner + 50ms Freezer (`F1`–`F8`) + `F5`/`F9` Time-Machine | *Attack on Titan 2 (A.O.T. 2)*, action RPGs |

---

## Ethical Anti-Cheat Shield

AetherSave is built strictly for **offline, single-player, and local mod-friendly PvE games**.
- `AntiCheatGuard` automatically inspects target processes and refuses attachment if **EasyAntiCheat (EAC)**, **BattlEye**, **Vanguard**, **Ricochet**, or competitive live-service multiplayer titles are detected.
- Never use memory trainers in public/competitive online lobbies.

---

## Quick Start (Zero Extra SDKs Required!)

Every Windows 10 & Windows 11 PC can compile and run **AetherSave** out of the box—no Visual Studio, Node.js, or Python installation needed:

```powershell
# 1. Compile standalone single-file AetherSave.exe (~150 KB native x64 binary)
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 2. (Optional) Run the 5-engine automated verification suite
.\AetherSave.exe --self-test

# 3. Launch AetherSave Studio Desktop Window + System Tray Hotkey Engine
.\AetherSave.exe
```

---

## Adding a New Game Profile (Zero Coding!)

Drop a 20-line JSON file into [`profiles/`](profiles/) to add custom save locations, ES3 encryption keys, fixed binary offsets, or guided Live Trainer presets:

```json
{
  "id": "my-game",
  "title": "My Offline Game",
  "developer": "Indie Studio",
  "engine": "Unity (Easy Save 3)",
  "modeBadge": "SAVE EDITOR + LIVE TRAINER",
  "accentColor": "#00F0FF",
  "processNames": "MyGame",
  "savePaths": ["%USERPROFILE%\\AppData\\LocalLow\\IndieStudio\\MyGame"],
  "filePattern": "*.es3",
  "saveFormat": "unity-es3",
  "es3Password": "optional_es3_password"
}
```

---

<details>
<summary><strong>Panduan Singkat (Bahasa Indonesia)</strong></summary>

### Cara Pakai AetherSave Studio
1. Klik dua kali **`AetherSave.exe`** (cukup 1 file `.exe` portabel, seluruh UI & profil game sudah menyatu di dalamnya!). Aplikasi akan membuka jendela desktop modern dan ikon *System Tray* di pojok kanan bawah Windows.
2. **Featured Game Hub:** Klik *Edit Save* pada save game yang otomatis terdeteksi di PC kamu (termasuk file latihan di folder `samples/`), atau pilih profil game seperti **R.E.P.O.** dan **Attack on Titan 2**.
3. **Universal Save Studio:** Ubah uang, darah, stamina, atau level lewat kartu *Smart Trainer* (`[MAX]`), lalu klik **Save & Auto-Backup** (otomatis mencadangkan file asli dengan verifikasi SHA-256).
4. **Live Memory Trainer:** Buka game offline kamu, pilih proses `.exe` gamenya, lakukan *First Scan* -> *Next Scan*, lalu kunci nilainya (*Freeze*) ke tombol **`F1`–`F8`**!
5. **Time-Machine (`F5` / `F9`):** Arahkan ke folder save game kamu — tekan **`F5`** saat main untuk simpan cepat, dan **`F9`** untuk memutar balik waktu kalau karaktermu mati!

</details>

---

## License

Released under the [MIT License](LICENSE).
