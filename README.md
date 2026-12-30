<div align="center">
  <img src="src/UI/logo.svg" alt="AetherSave Logo" width="110" />
  <h1>AetherSave Studio v1.3</h1>
  <p><strong>Universal Multi-Engine Save Editor &bull; Pro Win64 Memory Trainer &amp; In-Game HUD &bull; 1-Click VN Gallery Unlocker &bull; Permadeath Time-Machine</strong></p>
  <p>
    <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20(x64)-00F0FF?style=for-the-badge" alt="Platform" />
    <img src="https://img.shields.io/badge/Zero%20Dependencies-~200KB%20Single%20EXE-8B5CF6?style=for-the-badge" alt="Native EXE" />
    <img src="https://img.shields.io/badge/100%25%20Free%20%26%20Offline-No%20Accounts%20or%20Paywalls-10B981?style=for-the-badge" alt="Free Offline" />
    <img src="https://img.shields.io/badge/License-MIT-F59E0B?style=for-the-badge" alt="License" />
  </p>
</div>

---

## Why AetherSave Studio?

Web/desktop save editors fail completely on **checksum-locked binary saves** (like *Attack on Titan 2*), while bloated 300 MB commercial trainers (**WeMod / Wand**) force online accounts, break on minor game updates, lack save-file editing, and lock **In-Game Overlay Controls, Saved Mods, & Game Speed** behind subscriptions.

**AetherSave Studio v1.3** unites **four specialized offline engines into one ~200 KB zero-dependency Windows `.exe`**:

1. **Universal Multi-Engine Save Studio (with Pre-Save Diff Preview & Atomic Re-Parse Guard)**
   - Automatically discovers installed saves across **Unity (`AppData\LocalLow`)**, **Unreal Engine 4/5 (`Saved\SaveGames`)**, **Ren'Py (`AppData\Roaming\RenPy`)**, **Godot (`Godot\app_userdata`)**, **RPG Maker (XP / VX / VX Ace / MV / MZ)**, **NaniNovel**, and **`Documents\My Games`**.
   - **Pre-Save Selective Diff Preview & Overflow Warning** + **Atomic Staging & Re-Parse Verification** guarantees zero corrupted save files.
2. **Pro Win64 Live Memory Trainer, In-Game HUD (`F10`) & Tactical Bullet-Time (`F11`)**
   - **Always-On-Top Non-Activating In-Game HUD (`F10`)**: View live cheat states, speed mode, and backup status inside borderless/windowed games without stealing focus.
   - **Tactical Bullet-Time & Instant Pause (`F11`)**: Slow down boss fights (`0.5x`, `0.25x`) or pause unpausable cutscenes (`0.0x`) with zero DLL injection.
   - **Exact & Visual Health-Bar Range Scanner**: Hack stats with numbers (`Int16`, `Int32`, `Int64`, `Float`, `Double`) **or** visual HP/Stamina bars that show no numbers on screen!
   - **100% Free Saved Cheat Presets**: Save & reload trainer tables per game offline with zero paywalls.
3. **1-Click Gallery, CG & Scene Replay Unlocker**
   - Unlocks Title-Screen CG Galleries, Memory/Recollection Rooms, and Scene Replays across **Ren'Py (6/7/8)**, **RPG Maker MV & MZ (`global.rpgsave` + switches)**, **TyranoScript (`*_sf.sav`)**, **Unity Windows Registry (`PlayerPrefs`)**, and any loaded save tree.
4. **Time-Machine Permadeath & Checksum Guard (`F5` / `F9`)**
   - Instant SHA-256 verified directory/file snapshots. Press **`F5`** in-game to Quick-Save and **`F9`** to Rewind Time.

---

## Supported Game Engines & Formats (`v1.3`)

| Engine / Format | Extensions | Capabilities | Example Games |
| :--- | :--- | :--- | :--- |
| **Unity Easy Save 3** | `.es3` | Plain JSON, GZip, **AES-128-CBC (`PBKDF2-HMAC-SHA1`, 100 iter)** auto-decrypt/re-encrypt + **Game Folder ES3 Key Auto-Extractor** | *R.E.P.O.*, hundreds of Unity hits |
| **Unreal Engine 4 & 5** | `.sav` (`GVAS` / `PlZ`) | Raw & **Zlib / `PlZ` Double-Zlib Compressed `GVAS`** + `Int`, `UInt32`, `Int64`, `Float`, `Double`, `Bool`, & struct-aware **`StrProperty`** resizing | *Palworld* (Solo), UE4 / UE5 games |
| **RPG Maker XP / VX / Ace** | `.rxdata`, `.rvdata`, `.rvdata2` | Lossless multi-stream **Ruby Marshal 4.8** AST parser & dynamic Fixnum/String serializer | Thousands of classic RGSS1/2/3 JRPGs |
| **RPG Maker MV & MZ** | `.rpgsave`, `.rmmzsave` | Built-in **LZ-String Base64** codec & JSON tree editor + Global Gallery Unlocker | 1,000+ RPG Maker MV/MZ games |
| **Ren'Py Visual Novels** | `.save` + `game/` | **`.save` ZIP + Framed Python Pickle (Protocols 0–5)** story/affection/money editor + 1-Click CG Gallery Unlocker | Ren'Py 6 / 7 / 8 Visual Novels |
| **Godot Engine 3 & 4** | `.save`, `.tres`, `.cfg`, `.json` | Native **`FileAccess.store_var` Binary Variant** codec (4-byte aligned) + `.tres` resource & Base64/JSON | *Brotato*, *Dome Keeper*, Godot indies |
| **NaniNovel / Web / Tyrano** | `.nson`, `*_sf.sav`, `.json` | **RFC 1950 Zlib + Adler-32** JSON, GZip JSON, & URL-Encoded JSON | NaniNovel, TyranoScript, Twine/HTML5 |
| **XML & Config Saves** | `.xml`, `.ini`, `.cfg` | Structure-preserving XML & section-preserving INI | *Stardew Valley*, *UNDERTALE*, *PlayerPrefs* |
| **Checksummed Games** | *Live RAM* | Live Win64 Memory & Health-Bar Scanner + `F10` HUD + `F11` Bullet-Time + `F5`/`F9` Time-Machine | *Attack on Titan 2*, *Hollow Knight*, RPGs |

---

## Ethical Anti-Cheat Shield

AetherSave is built strictly for **offline, single-player, and local mod-friendly PvE games**.
- `AntiCheatGuard` inspects target processes and blocks attachment if **EasyAntiCheat (EAC)**, **BattlEye**, **Vanguard**, **Ricochet**, or competitive live-service multiplayer titles are running.

---

## Quick Start (Zero Extra SDKs Required!)

Every Windows 10 & Windows 11 PC compiles and runs **AetherSave** out of the box using the built-in .NET Framework x64 compiler—no Visual Studio, Node.js, Rust, or Python required:

```powershell
# 1. Compile standalone single-file AetherSave.exe
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 2. Run the 10-engine automated verification suite
.\AetherSave.exe --self-test

# 3. Launch AetherSave Studio + In-Game Hotkey & HUD Engine
.\AetherSave.exe
```

---

## License

Released under the [MIT License](LICENSE).
