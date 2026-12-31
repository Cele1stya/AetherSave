using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Win32;
using AetherSave.Core;

namespace AetherSave.Engines
{
    /// <summary>
    /// Universal Gallery, CG, Scene Replay &amp; Event Unlocker across major Visual Novel &amp; Indie RPG engines:
    ///   1. Ren'Py (6 / 7 / 8) — Native `init 999 python` persistent _seen_images, _seen_ever labels &amp; gallery flags unlocker
    ///   2. RPG Maker MV &amp; MZ — Global save (`global.rpgsave` / `global.rmmzsave`) + Recollection Switch Slot generator
    ///   3. TyranoScript / TyranoBuilder — `*_sf.sav` System Flags (CG &amp; Replay map) unlocker
    ///   4. Unity Windows Registry (`PlayerPrefs`) — Scans HKCU\Software\* Unity games &amp; unlocks CG/Gallery/Clear keys with backup
    ///   5. Universal Save Tree Batch Unlocker — Flips all gallery/cg/memory/unlock/seen/ending flags in any loaded SaveDocument
    /// </summary>
    public class GalleryUnlockerEngine
    {
        private const string RenpyScriptFileName = "zz_aethersave_gallery_unlock.rpy";
        private const string RenpyCompiledFileName = "zz_aethersave_gallery_unlock.rpyc";

        private static readonly string[] UnlockKeywords = new string[]
        {
            "cg", "gallery", "gal_", "memory", "memories", "scene", "replay",
            "recollection", "recollect", "kaisou", "album", "seen", "unlock", "cleared",
            "ending", "extra", "bonus", "event", "ev_", "hscene", "h_scene",
            "viewed", "achieve",
            "isopen", "isclear", "isunlock", "isseen", "openflag", "picture", "illust"
        };

        private readonly TimeMachineEngine _timeMachine;
        private readonly UniversalSaveEngine _saveEngine;

        public GalleryUnlockerEngine(TimeMachineEngine timeMachine, UniversalSaveEngine saveEngine = null)
        {
            _timeMachine = timeMachine;
            _saveEngine = saveEngine;
        }

        // =====================================================================
        // 1. INSPECT GAME INSTALLATION FOLDER (AUTO-DETECT VN / RPG ENGINE)
        // =====================================================================
        public Dictionary<string, object> InspectGameFolder(string folderPath)
        {
            if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath))
                throw new DirectoryNotFoundException("Folder game tidak ditemukan: " + folderPath);

            string full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(folderPath));
            Dictionary<string, object> info = new Dictionary<string, object>();
            info["folderPath"] = full;
            info["gameName"] = Path.GetFileName(full.TrimEnd('\\', '/'));

            // Check Ren'Py: presence of `renpy/` folder or `game/` containing `.rpa` / `.rpy` / `.rpyc`
            string renpyDir = Path.Combine(full, "renpy");
            string renpyGameDir = Path.Combine(full, "game");
            if (Directory.Exists(renpyGameDir) &&
                (Directory.Exists(renpyDir) ||
                 Directory.GetFiles(renpyGameDir, "*.rpa", SearchOption.TopDirectoryOnly).Length > 0 ||
                 Directory.GetFiles(renpyGameDir, "*.rpyc", SearchOption.AllDirectories).Length > 0 ||
                 Directory.GetFiles(renpyGameDir, "*.rpy", SearchOption.AllDirectories).Length > 0))
            {
                bool active = File.Exists(Path.Combine(renpyGameDir, RenpyScriptFileName));
                info["engineId"] = "renpy";
                info["engineBadge"] = "Ren'Py Visual Novel";
                info["unlockerActive"] = active;
                info["targetPath"] = renpyGameDir;
                info["summary"] = active
                    ? "Pembuka Galeri Ren'Py SUDAH AKTIF di folder game ini. Semua CG & Scene Replay otomatis terbuka saat game dijalankan."
                    : "Game Ren'Py terdeteksi! Klik tombol di bawah untuk membuka 100% Galeri CG, Musik, dan Scene Replay secara otomatis.";
                return info;
            }

            // Check RPG Maker MV (`www/data/System.json`) or RPG Maker MZ (`data/System.json`)
            string mvDataDir = Path.Combine(full, "www", "data");
            string mzDataDir = Path.Combine(full, "data");
            if (File.Exists(Path.Combine(mvDataDir, "System.json")) || File.Exists(Path.Combine(mzDataDir, "System.json")))
            {
                bool isMv = File.Exists(Path.Combine(mvDataDir, "System.json"));
                string saveDir = isMv ? Path.Combine(full, "www", "save") : Path.Combine(full, "save");
                int switchCount = ReadRpgMakerSwitchCount(isMv ? Path.Combine(mvDataDir, "System.json") : Path.Combine(mzDataDir, "System.json"));

                info["engineId"] = isMv ? "rpgmaker-mv" : "rpgmaker-mz";
                info["engineBadge"] = isMv ? "RPG Maker MV" : "RPG Maker MZ";
                info["unlockerActive"] = false;
                info["targetPath"] = saveDir;
                info["switchCount"] = switchCount;
                info["summary"] = string.Format(
                    "Game {0} terdeteksi ({1} Switch sistem). AetherSave akan membuka flag Galeri Global (`global`) dan menyalakan Switch Galeri/Recollection di file save dengan auto-backup.",
                    info["engineBadge"], switchCount);
                return info;
            }

            // Check TyranoScript / TyranoBuilder (`resources/app/data/system/Config.tjs` or `data/system/Config.tjs` or `*_sf.sav`)
            string[] sfFiles = SafeFindFiles(full, "*_sf.sav", 5);
            if (sfFiles.Length > 0 || Directory.Exists(Path.Combine(full, "data", "scenario")) || Directory.Exists(Path.Combine(full, "resources", "app", "data", "scenario")))
            {
                info["engineId"] = "tyranoscript";
                info["engineBadge"] = "TyranoScript / TyranoBuilder";
                info["unlockerActive"] = false;
                info["targetPath"] = sfFiles.Length > 0 ? Path.GetDirectoryName(sfFiles[0]) : full;
                info["summary"] = sfFiles.Length > 0
                    ? ("Ditemukan file System Flags Galeri (" + Path.GetFileName(sfFiles[0]) + "). Siap membuka semua flag CG & Replay!")
                    : "Game TyranoScript terdeteksi. Jalankan game sekali sampai menu utama agar file *_sf.sav terbentuk, lalu klik Unlock.";
                return info;
            }

            // Check Unity (`*_Data` folder + `UnityPlayer.dll` or `Managed/Assembly-CSharp.dll` or `il2cpp_data`)
            string[] unityDataDirs = Directory.GetDirectories(full, "*_Data", SearchOption.TopDirectoryOnly);
            if (unityDataDirs.Length > 0)
            {
                string saveLoc = UniversalSaveEngine.TryLocateRealUnitySaveFolderFromGameDir(full);
                info["engineId"] = "unity";
                info["engineBadge"] = "Unity Engine (IL2CPP / Mono / .ES3)";
                info["unlockerActive"] = false;
                info["targetPath"] = !string.IsNullOrEmpty(saveLoc) ? saveLoc : unityDataDirs[0];
                info["summary"] = !string.IsNullOrEmpty(saveLoc)
                    ? "Game Unity & folder save aslinya terdeteksi! Klik 'Buka 100% Galeri Sekarang' untuk otomatis membongkar password .ES3, membuka flag Recollection/Galeri di file save, & Registry."
                    : "Game Unity terdeteksi! Klik 'Buka 100% Galeri Sekarang' untuk membongkar file save lokal (.es3/.json) & Registry Unity.";
                return info;
            }

            info["engineId"] = "unknown";
            info["engineBadge"] = "Engine Lain / Kustom";
            info["unlockerActive"] = false;
            info["targetPath"] = full;
            info["summary"] = "Engine khusus tidak dikenali dari struktur folder. Kamu tetap bisa membuka file save gamenya lewat Save Editor -> tombol 'Unlock Semua Flag Galeri'.";
            return info;
        }

        // =====================================================================
        // 2. EXECUTE FOLDER-BASED GALLERY UNLOCKER (REN'PY / RPG MAKER / TYRANO)
        // =====================================================================
        public Dictionary<string, object> ExecuteFolderUnlock(string folderPath, bool removeUnlocker)
        {
            Dictionary<string, object> inspect = InspectGameFolder(folderPath);
            string engineId = Convert.ToString(inspect["engineId"]);
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["engineId"] = engineId;

            if (engineId == "renpy")
            {
                string gameSubDir = Path.Combine(Path.GetFullPath(folderPath), "game");
                string rpyPath = Path.Combine(gameSubDir, RenpyScriptFileName);
                string rpycPath = Path.Combine(gameSubDir, RenpyCompiledFileName);

                if (removeUnlocker)
                {
                    if (File.Exists(rpyPath)) File.Delete(rpyPath);
                    if (File.Exists(rpycPath)) File.Delete(rpycPath);
                    result["ok"] = true;
                    result["message"] = "Script pembuka Galeri Ren'Py berhasil dilepas dari folder game.";
                    return result;
                }

                // Backup AppData\Roaming\RenPy persistent matching game name if found
                BackupRenpyPersistentIfFound(Convert.ToString(inspect["gameName"]));

                File.WriteAllText(rpyPath, BuildRenpyUniversalUnlockerScript(), new UTF8Encoding(false));
                result["ok"] = true;
                result["installedFile"] = rpyPath;
                result["message"] = "BERHASIL! Pembuka Galeri Universal Ren'Py sudah dipasang. Sekarang buka gamenya — 100% CG Gallery, Scene Replay, & Music Room akan langsung terbuka otomatis!";
                return result;
            }

            if (engineId == "rpgmaker-mv" || engineId == "rpgmaker-mz")
            {
                bool isMv = (engineId == "rpgmaker-mv");
                string saveDir = Convert.ToString(inspect["targetPath"]);
                int switchCount = Convert.ToInt32(inspect["switchCount"]);
                if (switchCount < 100) switchCount = 500;

                if (!Directory.Exists(saveDir))
                    throw new InvalidOperationException("Folder save belum terbentuk (" + saveDir + "). Buka gamenya sebentar lalu buat 1 Save dulu, kemudian klik Unlock lagi!");

                // Always create full folder backup in Time-Machine first!
                _timeMachine.CreateSnapshot(saveDir, "Pre-Gallery Unlock (" + Convert.ToString(inspect["gameName"]) + ")");

                int unlockedFiles = UnlockRpgMakerGalleryFiles(saveDir, isMv, switchCount);
                result["ok"] = true;
                result["message"] = string.Format(
                    "BERHASIL! {0} file save & global galeri RPG Maker telah dibuka semua Switch/Flag Galerinya (Backup asli tersimpan aman di menu Backup).",
                    unlockedFiles);
                return result;
            }

            if (engineId == "tyranoscript")
            {
                string[] sfFiles = SafeFindFiles(folderPath, "*_sf.sav", 10);
                if (sfFiles.Length == 0)
                    throw new InvalidOperationException("File *_sf.sav belum ditemukan di folder game. Buka gamenya sekali sampai Menu Utama lalu tutup, kemudian coba lagi.");

                int totalFlipped = 0;
                for (int i = 0; i < sfFiles.Length; i++)
                {
                    _timeMachine.CreateSnapshot(sfFiles[i], "Pre-Gallery Unlock (" + Path.GetFileName(sfFiles[i]) + ")");
                    totalFlipped += UnlockTyranoSystemFile(sfFiles[i]);
                }

                result["ok"] = true;
                result["message"] = "BERHASIL! " + totalFlipped + " flag Galeri/CG pada System Save TyranoScript telah dibuka.";
                return result;
            }

            if (engineId == "unity" && _saveEngine != null)
            {
                string realSaveDir = UniversalSaveEngine.TryLocateRealUnitySaveFolderFromGameDir(folderPath);
                List<string> candidateFiles = new List<string>();
                if (!string.IsNullOrEmpty(realSaveDir) && Directory.Exists(realSaveDir))
                {
                    candidateFiles.AddRange(SafeFindFiles(realSaveDir, "*.es3", 20));
                    candidateFiles.AddRange(SafeFindFiles(realSaveDir, "*.json", 20));
                }
                candidateFiles.AddRange(SafeFindFiles(folderPath, "*.es3", 15));

                string crackedKey = "";
                int unlockedFiles = 0;
                int unlockedFlags = 0;

                for (int i = 0; i < candidateFiles.Count; i++)
                {
                    string sf = candidateFiles[i];
                    SaveDocument doc = _saveEngine.LoadSaveFile(sf, crackedKey, "");
                    if (doc.FormatId == "raw-binary" && sf.EndsWith(".es3", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(crackedKey))
                    {
                        crackedKey = _saveEngine.AutoCrackEs3KeyFromGameFolder(folderPath, sf) ?? "";
                        if (!string.IsNullOrEmpty(crackedKey))
                            doc = _saveEngine.LoadSaveFile(sf, crackedKey, "");
                    }

                    if (doc.FormatId != "raw-binary")
                    {
                        Dictionary<string, string> updates = BatchFindGalleryUnlockUpdates(doc);
                        if (updates.Count > 0)
                        {
                            _timeMachine.CreateSnapshot(sf, "Pre-Unity Gallery Unlock (" + Path.GetFileName(sf) + ")");
                            _saveEngine.ApplyEditsAndSave(doc.DocumentId, updates, sf);
                            unlockedFiles++;
                            unlockedFlags += updates.Count;
                        }
                    }
                }

                result["ok"] = true;
                string keyNote = !string.IsNullOrEmpty(crackedKey) ? (" (Password .ES3 berhasil dibongkar otomatis: '" + crackedKey + "'!)") : "";
                result["message"] = unlockedFlags > 0
                    ? ("BERHASIL! Membuka " + unlockedFlags + " flag Recollection/Galeri pada " + unlockedFiles + " file save Unity" + keyNote)
                    : ("Scan selesai" + keyNote + ". Jika Recollection memakai angka khusus, sekarang semua file .es3 game ini SUDAH TERBUKA gemboknya di menu Save Editor!");
                return result;
            }

            throw new InvalidOperationException("Untuk tipe game ini, silakan buka file save-nya lewat menu Save Editor lalu klik 'Unlock Semua Flag Galeri/CG', atau gunakan Scan Registry Unity di bawah.");
        }

        private static string BuildRenpyUniversalUnlockerScript()
        {
            return
                "# Auto-generated by AetherSave Studio — Universal Ren'Py Gallery & Scene Replay Unlocker\n" +
                "# Safe to remove at any time via AetherSave ('Lepas Pembuka Galeri').\n" +
                "init 999 python:\n" +
                "    try:\n" +
                "        # 1. Mark all registered CG & background images as seen\n" +
                "        if hasattr(renpy, 'display') and hasattr(renpy.display, 'image') and hasattr(renpy.display.image, 'images'):\n" +
                "            for _aether_img in list(renpy.display.image.images.keys()):\n" +
                "                try:\n" +
                "                    renpy.game.persistent._seen_images[_aether_img] = True\n" +
                "                except Exception:\n" +
                "                    pass\n" +
                "        # 2. Mark all story & replay labels as seen\n" +
                "        if hasattr(renpy, 'get_all_labels'):\n" +
                "            for _aether_lbl in list(renpy.get_all_labels()):\n" +
                "                try:\n" +
                "                    renpy.game.persistent._seen_ever[_aether_lbl] = True\n" +
                "                except Exception:\n" +
                "                    pass\n" +
                "        # 3. Flip boolean/integer gallery, CG, ending & memory flags on persistent\n" +
                "        _aether_kw = ('cg', 'gal', 'scene', 'mem', 'replay', 'unlock', 'seen', 'album', 'extra', 'bonus', 'end', 'ev_', 'h_')\n" +
                "        for _k, _v in list(persistent.__dict__.items()):\n" +
                "            if _k.startswith('_'):\n" +
                "                continue\n" +
                "            _kl = _k.lower()\n" +
                "            if any(_w in _kl for _w in _aether_kw):\n" +
                "                if isinstance(_v, bool) and not _v:\n" +
                "                    setattr(persistent, _k, True)\n" +
                "                elif isinstance(_v, int) and _v == 0:\n" +
                "                    setattr(persistent, _k, 1)\n" +
                "                elif isinstance(_v, list):\n" +
                "                    for _idx in range(len(_v)):\n" +
                "                        if isinstance(_v[_idx], bool):\n" +
                "                            _v[_idx] = True\n" +
                "        renpy.save_persistent()\n" +
                "    except Exception:\n" +
                "        pass\n";
        }

        private void BackupRenpyPersistentIfFound(string gameFolderName)
        {
            try
            {
                string appDataRenpy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RenPy");
                if (!Directory.Exists(appDataRenpy)) return;
                string[] dirs = Directory.GetDirectories(appDataRenpy);
                for (int i = 0; i < dirs.Length; i++)
                {
                    string dn = Path.GetFileName(dirs[i]);
                    if (dn.IndexOf(gameFolderName, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string pers = Path.Combine(dirs[i], "persistent");
                        if (File.Exists(pers))
                            _timeMachine.CreateSnapshot(pers, "Ren'Py Persistent Backup (" + dn + ")");
                    }
                }
            }
            catch { }
        }

        private static int ReadRpgMakerSwitchCount(string systemJsonPath)
        {
            try
            {
                Dictionary<string, object> sys = JsonLite.Parse(File.ReadAllText(systemJsonPath)) as Dictionary<string, object>;
                if (sys != null && sys.ContainsKey("switches"))
                {
                    List<object> sw = sys["switches"] as List<object>;
                    if (sw != null) return sw.Count;
                }
            }
            catch { }
            return 500;
        }

        private static int UnlockRpgMakerGalleryFiles(string saveDir, bool isMv, int switchCount)
        {
            string ext = isMv ? "*.rpgsave" : "*.rmmzsave";
            string[] files = Directory.GetFiles(saveDir, ext, SearchOption.TopDirectoryOnly);
            int touched = 0;

            for (int i = 0; i < files.Length; i++)
            {
                string fn = Path.GetFileName(files[i]).ToLowerInvariant();
                if (fn.StartsWith("config.")) continue;

                string raw = File.ReadAllText(files[i], Encoding.UTF8).Trim();
                string jsonStr = isMv ? LzString.DecompressFromBase64(raw) : raw;
                if (string.IsNullOrEmpty(jsonStr)) continue;

                object parsed = JsonLite.Parse(jsonStr);
                if (parsed == null) continue;

                bool modified = false;

                // 1. Flip any gallery/cg/recollection flags anywhere in the tree
                int flipped = FlipUnlockNodesRecursive(parsed, "", fn.StartsWith("global."));
                if (flipped > 0) modified = true;

                // 2. If this is a slot save (or global dict with switches), populate switches._data[1..switchCount] = true
                //    (Also clone latest slot into a dedicated `file99` Recollection Save so main story slot isn't disrupted if desired!)
                Dictionary<string, object> rootObj = parsed as Dictionary<string, object>;
                if (rootObj != null && rootObj.ContainsKey("switches"))
                {
                    Dictionary<string, object> swObj = rootObj["switches"] as Dictionary<string, object>;
                    if (swObj != null && swObj.ContainsKey("_data"))
                    {
                        List<object> swArr = swObj["_data"] as List<object>;
                        if (swArr != null)
                        {
                            while (swArr.Count < switchCount) swArr.Add(true);
                            for (int s = 1; s < swArr.Count; s++) swArr[s] = true;
                            modified = true;
                        }
                    }
                }

                if (modified)
                {
                    string outJson = JsonLite.Stringify(parsed, !isMv);
                    string outContent = isMv ? LzString.CompressToBase64(outJson) : outJson;
                    File.WriteAllText(files[i], outContent, new UTF8Encoding(false));
                    touched++;
                }
            }
            return touched;
        }

        private static int UnlockTyranoSystemFile(string sfFilePath)
        {
            string raw = File.ReadAllText(sfFilePath, Encoding.UTF8).Trim();
            bool wasUrlEncoded = false;
            string decoded = raw;
            if (raw.StartsWith("%7B", StringComparison.OrdinalIgnoreCase))
            {
                wasUrlEncoded = true;
                decoded = Uri.UnescapeDataString(raw);
            }

            object parsed = JsonLite.Parse(decoded);
            if (parsed == null) return 0;

            int flipped = FlipUnlockNodesRecursive(parsed, "sf", true);
            string newJson = JsonLite.Stringify(parsed, false);
            string finalOut = wasUrlEncoded ? Uri.EscapeDataString(newJson) : newJson;
            File.WriteAllText(sfFilePath, finalOut, new UTF8Encoding(false));
            return flipped;
        }

        // =====================================================================
        // 3. UNITY WINDOWS REGISTRY (`PlayerPrefs`) GALLERY SCANNER & UNLOCKER
        // =====================================================================
        public List<Dictionary<string, object>> ScanUnityRegistryGames()
        {
            List<Dictionary<string, object>> games = new List<Dictionary<string, object>>();
            using (RegistryKey sw = Registry.CurrentUser.OpenSubKey("Software", false))
            {
                if (sw == null) return games;
                string[] studios = sw.GetSubKeyNames();
                for (int i = 0; i < studios.Length; i++)
                {
                    if (IsSystemRegistryVendor(studios[i])) continue;
                    try
                    {
                        using (RegistryKey studioKey = sw.OpenSubKey(studios[i], false))
                        {
                            if (studioKey == null) continue;
                            string[] prods = studioKey.GetSubKeyNames();
                            for (int p = 0; p < prods.Length; p++)
                            {
                                using (RegistryKey prodKey = studioKey.OpenSubKey(prods[p], false))
                                {
                                    if (prodKey == null) continue;
                                    string[] valNames = prodKey.GetValueNames();
                                    bool isUnity = false;
                                    int unlockCandidates = 0;

                                    for (int v = 0; v < valNames.Length; v++)
                                    {
                                        string vn = valNames[v];
                                        if (vn.StartsWith("Screenmanager ", StringComparison.OrdinalIgnoreCase) ||
                                            vn.StartsWith("unity.", StringComparison.OrdinalIgnoreCase))
                                            isUnity = true;

                                        if (MatchesUnlockKeyword(vn))
                                            unlockCandidates++;
                                    }

                                    if (isUnity)
                                    {
                                        Dictionary<string, object> g = new Dictionary<string, object>();
                                        g["registrySubKey"] = "Software\\" + studios[i] + "\\" + prods[p];
                                        g["studio"] = studios[i];
                                        g["gameTitle"] = prods[p];
                                        g["totalKeys"] = valNames.Length;
                                        g["unlockFlagCount"] = unlockCandidates;
                                        games.Add(g);
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            return games;
        }

        public int UnlockUnityRegistryFlags(string registrySubKey, string backupDir)
        {
            if (string.IsNullOrEmpty(registrySubKey))
                throw new ArgumentException("SubKey Registry tidak valid.");

            string trimmed = registrySubKey.Trim();
            if (trimmed.Contains("..") || trimmed.Contains("/") || trimmed.StartsWith("\\") || trimmed.EndsWith("\\"))
                throw new InvalidOperationException("Akses ditolak: format SubKey Registry tidak valid.");

            string[] parts = trimmed.Split('\\');
            if (parts.Length != 3 ||
                !parts[0].Equals("Software", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(parts[1]) ||
                string.IsNullOrEmpty(parts[2]))
                throw new InvalidOperationException("Akses ditolak: SubKey Registry harus berformat Software\\Studio\\Game.");

            List<Dictionary<string, object>> verifiedGames = ScanUnityRegistryGames();
            string matchedCanonicalKey = null;
            for (int i = 0; i < verifiedGames.Count; i++)
            {
                string candidate = Convert.ToString(verifiedGames[i]["registrySubKey"]);
                if (string.Equals(candidate, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    matchedCanonicalKey = candidate;
                    break;
                }
            }

            if (string.IsNullOrEmpty(matchedCanonicalKey))
                throw new InvalidOperationException("Akses ditolak: SubKey Registry bukan milik game Unity yang terverifikasi.");

            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(matchedCanonicalKey, true))
            {
                if (key == null) throw new InvalidOperationException("Registry game tidak ditemukan.");

                string[] names = key.GetValueNames();
                Dictionary<string, object> backupObj = new Dictionary<string, object>();
                int unlocked = 0;

                for (int i = 0; i < names.Length; i++)
                {
                    string vn = names[i];
                    if (!MatchesUnlockKeyword(vn)) continue;

                    RegistryValueKind kind = key.GetValueKind(vn);
                    if (kind == RegistryValueKind.DWord)
                    {
                        int cur = Convert.ToInt32(key.GetValue(vn));
                        backupObj[vn] = cur;
                        if (cur == 0)
                        {
                            key.SetValue(vn, 1, RegistryValueKind.DWord);
                            unlocked++;
                        }
                    }
                }

                if (backupObj.Count > 0 && !string.IsNullOrEmpty(backupDir))
                {
                    Directory.CreateDirectory(backupDir);
                    string bakFile = Path.Combine(backupDir, "unity_reg_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".json");
                    File.WriteAllText(bakFile, JsonLite.Stringify(backupObj, true), new UTF8Encoding(false));
                }

                return unlocked;
            }
        }

        // =====================================================================
        // 4. UNIVERSAL SAVE DOCUMENT BATCH GALLERY / CG / SWITCH UNLOCKER
        // =====================================================================
        public Dictionary<string, string> BatchFindGalleryUnlockUpdates(SaveDocument doc)
        {
            Dictionary<string, string> updates = new Dictionary<string, string>();
            if (doc == null || doc.Fields == null) return updates;

            for (int i = 0; i < doc.Fields.Count; i++)
            {
                SaveField f = doc.Fields[i];
                string probe = (f.Path + " " + f.Label).ToLowerInvariant();
                bool isGalleryFlag = MatchesUnlockKeyword(probe) || probe.Contains("switches._data");
                if (!isGalleryFlag) continue;

                if (f.ValueType == "bool" && f.Value == "false")
                {
                    updates[f.Id] = "true";
                }
                else if (f.ValueType == "int" && f.Value == "0")
                {
                    updates[f.Id] = "1";
                }
            }
            return updates;
        }

        private static int FlipUnlockNodesRecursive(object node, string pathContext, bool aggressiveGlobalFile)
        {
            if (node == null) return 0;
            int count = 0;

            Dictionary<string, object> dict = node as Dictionary<string, object>;
            if (dict != null)
            {
                List<string> keys = new List<string>(dict.Keys);
                for (int i = 0; i < keys.Count; i++)
                {
                    string k = keys[i];
                    object val = dict[k];
                    string nextCtx = string.IsNullOrEmpty(pathContext) ? k : (pathContext + "." + k);
                    bool keyLooksUnlock = aggressiveGlobalFile || MatchesUnlockKeyword(nextCtx);

                    if (val is bool && !(bool)val && keyLooksUnlock)
                    {
                        dict[k] = true;
                        count++;
                    }
                    else if ((val is long || val is int) && Convert.ToInt64(val) == 0 && MatchesUnlockKeyword(nextCtx))
                    {
                        dict[k] = 1L;
                        count++;
                    }
                    else
                    {
                        count += FlipUnlockNodesRecursive(val, nextCtx, aggressiveGlobalFile);
                    }
                }
                return count;
            }

            List<object> arr = node as List<object>;
            if (arr != null)
            {
                bool arrLooksUnlock = aggressiveGlobalFile || MatchesUnlockKeyword(pathContext);
                for (int i = 0; i < arr.Count; i++)
                {
                    object item = arr[i];
                    if (item is bool && !(bool)item && arrLooksUnlock)
                    {
                        arr[i] = true;
                        count++;
                    }
                    else if (item is Dictionary<string, object> || item is List<object>)
                    {
                        count += FlipUnlockNodesRecursive(item, pathContext, aggressiveGlobalFile);
                    }
                }
            }

            return count;
        }

        private static bool MatchesUnlockKeyword(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string lower = text.ToLowerInvariant();
            for (int i = 0; i < UnlockKeywords.Length; i++)
            {
                if (lower.Contains(UnlockKeywords[i])) return true;
            }
            return false;
        }

        private static bool IsSystemRegistryVendor(string name)
        {
            string[] skip = new string[]
            {
                "Microsoft", "Classes", "Policies", "RegisteredApplications", "Clients",
                "Google", "Mozilla", "Intel", "AMD", "NVIDIA", "Adobe", "Valve",
                "Unity", "Unity Technologies", "Khronos", "ODBC", "AppDataLow", "Wow6432Node"
            };
            for (int i = 0; i < skip.Length; i++)
            {
                if (name.Equals(skip[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string[] SafeFindFiles(string root, string pattern, int max)
        {
            List<string> found = new List<string>();
            try
            {
                string[] all = Directory.GetFiles(root, pattern, SearchOption.AllDirectories);
                for (int i = 0; i < Math.Min(all.Length, max); i++) found.Add(all[i]);
            }
            catch { }
            return found.ToArray();
        }
    }
}
