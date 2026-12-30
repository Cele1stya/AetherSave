using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using AetherSave.Core;

namespace AetherSave.Core
{
    /// <summary>
    /// Loads embedded built-in JSON game schemas AND community-extensible external profiles/*.json,
    /// plus auto-discovers installed game saves across Unity, Unreal Engine 4/5, Ren'Py, Godot, RPG Maker, and My Games.
    /// </summary>
    public static class ProfileManager
    {
        public static List<GameProfile> LoadProfiles(string profilesDir)
        {
            Dictionary<string, GameProfile> byId = new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);
            List<string> order = new List<string>();

            // 1. Load built-in embedded profiles from single-file AetherSave.exe resources
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                string[] resNames = asm.GetManifestResourceNames();
                Array.Sort(resNames, StringComparer.OrdinalIgnoreCase);
                for (int r = 0; r < resNames.Length; r++)
                {
                    if (!resNames[r].StartsWith("Profile.", StringComparison.OrdinalIgnoreCase)) continue;
                    using (Stream s = asm.GetManifestResourceStream(resNames[r]))
                    {
                        if (s == null) continue;
                        using (StreamReader sr = new StreamReader(s))
                        {
                            GameProfile ep = ParseProfileJson(sr.ReadToEnd());
                            if (ep != null && !string.IsNullOrEmpty(ep.Id))
                            {
                                if (!byId.ContainsKey(ep.Id)) order.Add(ep.Id);
                                byId[ep.Id] = ep;
                            }
                        }
                    }
                }
            }
            catch { }

            // 2. Load/override with external profiles/*.json folder if present next to the exe
            if (!string.IsNullOrEmpty(profilesDir) && Directory.Exists(profilesDir))
            {
                string[] files = Directory.GetFiles(profilesDir, "*.json");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < files.Length; i++)
                {
                    try
                    {
                        GameProfile p = ParseProfileJson(File.ReadAllText(files[i]));
                        if (p != null && !string.IsNullOrEmpty(p.Id))
                        {
                            if (!byId.ContainsKey(p.Id)) order.Add(p.Id);
                            byId[p.Id] = p;
                        }
                    }
                    catch { }
                }
            }

            List<GameProfile> list = new List<GameProfile>();
            for (int i = 0; i < order.Count; i++)
                list.Add(byId[order[i]]);
            return list;
        }

        private static GameProfile ParseProfileJson(string jsonText)
        {
            Dictionary<string, object> d = JsonLite.Parse(jsonText) as Dictionary<string, object>;
            if (d == null) return null;

            GameProfile p = new GameProfile();
            p.Id = GetStr(d, "id");
            p.Title = GetStr(d, "title");
            p.Developer = GetStr(d, "developer");
            p.Engine = GetStr(d, "engine");
            p.ModeBadge = GetStr(d, "modeBadge");
            p.AccentColor = GetStr(d, "accentColor");
            p.ProcessNames = GetStr(d, "processNames");
            p.FilePattern = GetStr(d, "filePattern");
            p.SaveFormat = GetStr(d, "saveFormat");
            p.Es3Password = GetStr(d, "es3Password");
            p.Notes = GetStr(d, "notes");

            List<object> sp = GetList(d, "savePaths");
            if (sp != null)
            {
                for (int s = 0; s < sp.Count; s++)
                    p.SavePaths.Add(Convert.ToString(sp[s]));
            }

            List<object> bfList = GetList(d, "binaryFields");
            if (bfList != null)
            {
                for (int b = 0; b < bfList.Count; b++)
                {
                    Dictionary<string, object> bd = bfList[b] as Dictionary<string, object>;
                    if (bd == null) continue;
                    BinaryFieldSpec spec = new BinaryFieldSpec();
                    spec.Id = GetStr(bd, "id");
                    spec.Label = GetStr(bd, "label");
                    spec.Category = GetStr(bd, "category");
                    spec.Offset = GetLong(bd, "offset");
                    spec.DataType = GetStr(bd, "dataType");
                    spec.BigEndian = GetBool(bd, "bigEndian");
                    spec.SuggestedMax = GetLong(bd, "suggestedMax");
                    spec.QuickAdd = GetLong(bd, "quickAdd");
                    p.BinaryFields.Add(spec);
                }
            }

            List<object> tpList = GetList(d, "trainerPresets");
            if (tpList != null)
            {
                for (int t = 0; t < tpList.Count; t++)
                {
                    Dictionary<string, object> td = tpList[t] as Dictionary<string, object>;
                    if (td == null) continue;
                    TrainerPresetSpec tp = new TrainerPresetSpec();
                    tp.Id = GetStr(td, "id");
                    tp.Label = GetStr(td, "label");
                    tp.Description = GetStr(td, "description");
                    tp.Category = GetStr(td, "category");
                    tp.Hotkey = GetStr(td, "hotkey");
                    tp.ValueType = GetStr(td, "valueType");
                    tp.DefaultValue = GetStr(td, "defaultValue");
                    tp.AobPattern = GetStr(td, "aobPattern");
                    tp.Hint = GetStr(td, "hint");
                    p.TrainerPresets.Add(tp);
                }
            }

            return p;
        }

        public static List<Dictionary<string, object>> AutoDiscoverLocalSaves(List<GameProfile> profiles)
        {
            List<Dictionary<string, object>> discovered = new List<Dictionary<string, object>>();
            HashSet<string> seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Scan known game profile save directories (skip generic root folders)
            for (int i = 0; i < profiles.Count; i++)
            {
                GameProfile p = profiles[i];
                for (int s = 0; s < p.SavePaths.Count; s++)
                {
                    string rawTemplate = (p.SavePaths[s] ?? "").Trim();
                    if (string.IsNullOrEmpty(rawTemplate) ||
                        string.Equals(rawTemplate, "%LOCALAPPDATA%", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(rawTemplate, "%APPDATA%", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string expanded = Environment.ExpandEnvironmentVariables(rawTemplate);
                    if (!Directory.Exists(expanded)) continue;

                    string[] patterns = (string.IsNullOrEmpty(p.FilePattern) ? "*.*" : p.FilePattern).Split(';');
                    for (int patIdx = 0; patIdx < patterns.Length; patIdx++)
                    {
                        try
                        {
                            string[] files = Directory.GetFiles(expanded, patterns[patIdx].Trim(), SearchOption.AllDirectories);
                            for (int f = 0; f < Math.Min(files.Length, 16); f++)
                            {
                                FileInfo fi = new FileInfo(files[f]);
                                if (IsNoiseFile(fi) || seenPaths.Contains(fi.FullName)) continue;
                                seenPaths.Add(fi.FullName);
                                discovered.Add(BuildSaveHitEntry(p.Id, p.Title, p.Engine, fi));
                            }
                        }
                        catch { }
                    }
                }
            }

            // 2. Unity Engine Ecosystem: %USERPROFILE%\AppData\LocalLow\<Studio>\<Game>
            try
            {
                string localLow = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
                if (Directory.Exists(localLow))
                {
                    string[] studios = Directory.GetDirectories(localLow);
                    for (int st = 0; st < Math.Min(studios.Length, 80); st++)
                    {
                        string studioName = Path.GetFileName(studios[st]);
                        if (IsIgnoredVendorFolder(studioName)) continue;

                        string[] gameDirs;
                        try { gameDirs = Directory.GetDirectories(studios[st]); } catch { continue; }

                        for (int gd = 0; gd < Math.Min(gameDirs.Length, 12); gd++)
                        {
                            string gameName = Path.GetFileName(gameDirs[gd]);
                            ScanFolderForCleanSaves(
                                gameDirs[gd],
                                gameName + " (" + studioName + ")",
                                "Unity Engine",
                                new string[] { "*.es3", "*.sav", "*.nson", "save*.json", "slot*.json", "player*.json", "*.rpgsave", "*.rmmzsave" },
                                seenPaths,
                                discovered);
                        }
                    }
                }
            }
            catch { }

            // 3. Unreal Engine 4 & 5 Ecosystem: %LOCALAPPDATA%\<Game>\Saved\SaveGames\*.sav
            try
            {
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (Directory.Exists(localApp))
                {
                    string[] dirs = Directory.GetDirectories(localApp);
                    for (int i = 0; i < Math.Min(dirs.Length, 200); i++)
                    {
                        string folderName = Path.GetFileName(dirs[i]);
                        if (IsIgnoredVendorFolder(folderName)) continue;

                        string ueSaveDir = Path.Combine(dirs[i], "Saved", "SaveGames");
                        if (Directory.Exists(ueSaveDir))
                        {
                            ScanFolderForCleanSaves(
                                ueSaveDir,
                                HumanizeFolderTitle(folderName) + " (Unreal Engine)",
                                "Unreal Engine 4/5",
                                new string[] { "*.sav" },
                                seenPaths,
                                discovered);
                        }
                    }
                }
            }
            catch { }

            // 4. Ren'Py Visual Novels (%APPDATA%\RenPy\<Game>\*.save) & Godot Engine (%APPDATA%\Godot\app_userdata\<Game>)
            try
            {
                string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string renpyRoot = Path.Combine(roaming, "RenPy");
                if (Directory.Exists(renpyRoot))
                {
                    string[] vnDirs = Directory.GetDirectories(renpyRoot);
                    for (int i = 0; i < Math.Min(vnDirs.Length, 60); i++)
                    {
                        string vnName = Path.GetFileName(vnDirs[i]);
                        if (vnName.StartsWith("launcher", StringComparison.OrdinalIgnoreCase)) continue;
                        ScanFolderForCleanSaves(
                            vnDirs[i],
                            CleanRenpyTitle(vnName) + " (Ren'Py)",
                            "Ren'Py Visual Novel",
                            new string[] { "*.save" },
                            seenPaths,
                            discovered);
                    }
                }

                string godotRoot = Path.Combine(roaming, "Godot", "app_userdata");
                if (Directory.Exists(godotRoot))
                {
                    string[] gdDirs = Directory.GetDirectories(godotRoot);
                    for (int i = 0; i < Math.Min(gdDirs.Length, 60); i++)
                    {
                        string gdName = Path.GetFileName(gdDirs[i]);
                        ScanFolderForCleanSaves(
                            gdDirs[i],
                            gdName + " (Godot)",
                            "Godot Engine",
                            new string[] { "*.save", "*.json", "*.tres", "*.cfg", "*.dat" },
                            seenPaths,
                            discovered);
                    }
                }
            }
            catch { }

            // 5. Documents\My Games\<Game> (Indie, RPG Maker, & PC Classics)
            try
            {
                string myGames = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games");
                if (Directory.Exists(myGames))
                {
                    string[] mgDirs = Directory.GetDirectories(myGames);
                    for (int i = 0; i < Math.Min(mgDirs.Length, 60); i++)
                    {
                        string gName = Path.GetFileName(mgDirs[i]);
                        if (IsIgnoredVendorFolder(gName)) continue;
                        ScanFolderForCleanSaves(
                            mgDirs[i],
                            gName,
                            "PC Game",
                            new string[] { "*.sav", "*.es3", "*.rpgsave", "*.rmmzsave", "*.rvdata2", "*.rvdata", "*.rxdata", "save*.json" },
                            seenPaths,
                            discovered);
                    }
                }
            }
            catch { }

            // Sort newest modified first
            discovered.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                string ta = Convert.ToString(a["lastModified"]);
                string tb = Convert.ToString(b["lastModified"]);
                return string.CompareOrdinal(tb, ta);
            });

            return discovered;
        }

        private static void ScanFolderForCleanSaves(
            string gameDir,
            string displayTitle,
            string defaultEngine,
            string[] patterns,
            HashSet<string> seenPaths,
            List<Dictionary<string, object>> discovered)
        {
            for (int p = 0; p < patterns.Length; p++)
            {
                string[] files;
                try { files = Directory.GetFiles(gameDir, patterns[p], SearchOption.AllDirectories); } catch { continue; }
                for (int f = 0; f < Math.Min(files.Length, 8); f++)
                {
                    FileInfo fi = new FileInfo(files[f]);
                    if (IsNoiseFile(fi) || seenPaths.Contains(fi.FullName)) continue;

                    seenPaths.Add(fi.FullName);
                    string lowerFull = fi.FullName.ToLowerInvariant();
                    bool isRepo = lowerFull.Contains("semiwork\\repo");
                    string profId = isRepo ? "repo" : "";
                    string title = isRepo ? "R.E.P.O." : displayTitle;
                    string ext = fi.Extension.ToLowerInvariant();
                    string engine = ext == ".es3" ? "Unity (.es3)" :
                                    (ext == ".sav" ? defaultEngine :
                                    (ext == ".rpgsave" || ext == ".rmmzsave" || ext == ".rvdata2" || ext == ".rvdata" || ext == ".rxdata" ? "RPG Maker" : defaultEngine));
                    discovered.Add(BuildSaveHitEntry(profId, title, engine, fi));
                }
            }
        }

        private static bool IsNoiseFile(FileInfo fi)
        {
            if (fi == null || !fi.Exists) return true;
            if (fi.Length == 0 || fi.Length > 60 * 1024 * 1024) return true;
            string lowerFull = fi.FullName.ToLowerInvariant();
            string lowerName = fi.Name.ToLowerInvariant();
            if (lowerFull.Contains("\\unity\\") || lowerFull.Contains("\\crashes\\") || lowerFull.Contains("\\logs\\") ||
                lowerFull.Contains("\\shader") || lowerFull.Contains("\\cache\\") || lowerFull.Contains("\\telemetry"))
                return true;
            if (lowerName == "steam_autocloud.vdf" || lowerName.EndsWith(".log") || lowerName.EndsWith(".tmp") ||
                lowerName.EndsWith(".bak") || lowerName.Contains("crash"))
                return true;
            return false;
        }

        private static string CleanRenpyTitle(string rawDir)
        {
            int dash = rawDir.LastIndexOf('-');
            if (dash > 2)
            {
                string suffix = rawDir.Substring(dash + 1);
                long dummy;
                if (long.TryParse(suffix, out dummy))
                    return rawDir.Substring(0, dash);
            }
            return rawDir;
        }

        private static string HumanizeFolderTitle(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "Game";
            return raw.Replace("_", " ");
        }

        private static Dictionary<string, object> BuildSaveHitEntry(string profileId, string gameTitle, string engine, FileInfo fi)
        {
            string kindBadge = "Save Data";
            string lowerName = fi.Name.ToLowerInvariant();
            if (lowerName.Contains("meta") || lowerName.Contains("setting") || lowerName.Contains("config") || lowerName.Contains("option") || lowerName.Contains("input"))
                kindBadge = "Settings / Kosmetik";
            else if (lowerName.StartsWith("global.") || lowerName.Contains("persistent") || lowerName.EndsWith("_sf.sav"))
                kindBadge = "Global / Galeri";

            Dictionary<string, object> hit = new Dictionary<string, object>();
            hit["profileId"] = profileId;
            hit["gameTitle"] = gameTitle;
            hit["engine"] = engine;
            hit["kindBadge"] = kindBadge;
            hit["fileName"] = fi.Name;
            hit["filePath"] = fi.FullName;
            hit["sizeBytes"] = fi.Length;
            hit["lastModified"] = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
            return hit;
        }

        private static bool IsIgnoredVendorFolder(string folderName)
        {
            string n = (folderName ?? "").ToLowerInvariant();
            return n == "microsoft" || n == "google" || n == "mozilla" || n == "adobe" ||
                   n == "intel" || n == "nvidia" || n == "nvidia corporation" || n == "amd" ||
                   n == "unity" || n == "temp" || n == "packages" || n == "connecteddevicesplatform" ||
                   n == "d3dscache" || n == "cef" || n == "discord" || n == "steam" ||
                   n == "epicgameslauncher" || n == "unrealengine" || n == "crashreportclient" ||
                   n == "programs" || n == "pip" || n == "npm-cache" || n == "yarn";
        }

        private static string GetStr(Dictionary<string, object> d, string k)
        {
            object v;
            return (d != null && d.TryGetValue(k, out v) && v != null) ? Convert.ToString(v) : "";
        }

        private static long GetLong(Dictionary<string, object> d, string k)
        {
            object v;
            return (d != null && d.TryGetValue(k, out v) && v != null) ? Convert.ToInt64(v) : 0L;
        }

        private static bool GetBool(Dictionary<string, object> d, string k)
        {
            object v;
            return (d != null && d.TryGetValue(k, out v) && v is bool) && (bool)v;
        }

        private static List<object> GetList(Dictionary<string, object> d, string k)
        {
            object v;
            return (d != null && d.TryGetValue(k, out v)) ? (v as List<object>) : null;
        }
    }
}
