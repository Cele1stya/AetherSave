using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using AetherSave.Core;

namespace AetherSave.Core
{
    /// <summary>
    /// Loads embedded built-in JSON game schemas AND community-extensible external profiles/*.json,
    /// plus auto-discovers installed game saves on the PC.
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

            // 1. Scan known game profile save directories (skip overly broad root folders like %LOCALAPPDATA%)
            for (int i = 0; i < profiles.Count; i++)
            {
                GameProfile p = profiles[i];
                for (int s = 0; s < p.SavePaths.Count; s++)
                {
                    string rawTemplate = p.SavePaths[s];
                    if (string.Equals(rawTemplate.Trim(), "%LOCALAPPDATA%", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string expanded = Environment.ExpandEnvironmentVariables(rawTemplate);
                    if (!Directory.Exists(expanded)) continue;

                    string pattern = string.IsNullOrEmpty(p.FilePattern) ? "*.*" : p.FilePattern;
                    try
                    {
                        string[] files = Directory.GetFiles(expanded, pattern, SearchOption.AllDirectories);
                        for (int f = 0; f < Math.Min(files.Length, 20); f++)
                        {
                            FileInfo fi = new FileInfo(files[f]);
                            if (seenPaths.Contains(fi.FullName)) continue;
                            seenPaths.Add(fi.FullName);

                            discovered.Add(BuildSaveHitEntry(p.Id, p.Title, p.Engine, fi));
                        }
                    }
                    catch { }
                }
            }

            // 2. Clean heuristic scan of %UserProfile%\AppData\LocalLow for Unity (.es3 / save*.json / *.sav)
            try
            {
                string localLow = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
                if (Directory.Exists(localLow))
                {
                    string[] studios = Directory.GetDirectories(localLow);
                    for (int st = 0; st < Math.Min(studios.Length, 60); st++)
                    {
                        string studioName = Path.GetFileName(studios[st]);
                        if (IsIgnoredVendorFolder(studioName)) continue;

                        string[] gameDirs;
                        try { gameDirs = Directory.GetDirectories(studios[st]); } catch { continue; }

                        for (int gd = 0; gd < Math.Min(gameDirs.Length, 10); gd++)
                        {
                            string gameName = Path.GetFileName(gameDirs[gd]);
                            ScanFolderForCleanSaves(gameDirs[gd], studioName, gameName, seenPaths, discovered);
                        }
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
            string studioName,
            string gameName,
            HashSet<string> seenPaths,
            List<Dictionary<string, object>> discovered)
        {
            string[] patterns = new string[] { "*.es3", "*.sav", "*.rpgsave", "*.rmmzsave" };
            for (int p = 0; p < patterns.Length; p++)
            {
                string[] files;
                try { files = Directory.GetFiles(gameDir, patterns[p], SearchOption.AllDirectories); } catch { continue; }
                for (int f = 0; f < Math.Min(files.Length, 8); f++)
                {
                    FileInfo fi = new FileInfo(files[f]);
                    if (seenPaths.Contains(fi.FullName)) continue;
                    // Ignore Unity telemetry / crash / log / cache files
                    string lowerFull = fi.FullName.ToLowerInvariant();
                    if (lowerFull.Contains("\\unity\\") || lowerFull.Contains("\\crashes\\") || lowerFull.Contains("\\logs\\"))
                        continue;

                    seenPaths.Add(fi.FullName);
                    bool isRepo = lowerFull.Contains("semiwork\\repo");
                    string profId = isRepo ? "repo" : "";
                    string title = isRepo ? "R.E.P.O." : (gameName + " (" + studioName + ")");
                    string engine = fi.Extension.Equals(".es3", StringComparison.OrdinalIgnoreCase) ? "Unity (.es3)" :
                                    (fi.Extension.Equals(".sav", StringComparison.OrdinalIgnoreCase) ? "Unreal / Binary (.sav)" : "RPG Maker");
                    discovered.Add(BuildSaveHitEntry(profId, title, engine, fi));
                }
            }
        }

        private static Dictionary<string, object> BuildSaveHitEntry(string profileId, string gameTitle, string engine, FileInfo fi)
        {
            string kindBadge = "Save Data";
            string lowerName = fi.Name.ToLowerInvariant();
            string lowerFull = fi.FullName.ToLowerInvariant();
            if (lowerName.Contains("meta") || lowerName.Contains("setting") || lowerName.Contains("config") || lowerName.Contains("option"))
                kindBadge = "Settings / Kosmetik";
            else if (lowerFull.Contains("\\saves\\repo_save"))
                kindBadge = "Save Run Utama";

            Dictionary<string, object> hit = new Dictionary<string, object>();
            hit["profileId"] = profileId;
            hit["gameTitle"] = gameTitle;
            hit["kindBadge"] = kindBadge;
            hit["engine"] = engine;
            hit["filePath"] = fi.FullName;
            hit["fileName"] = fi.Name;
            hit["folderPath"] = fi.DirectoryName;
            hit["lastModified"] = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
            hit["sizeBytes"] = fi.Length;
            return hit;
        }

        private static bool IsIgnoredVendorFolder(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string[] skip = new string[] { "Microsoft", "Unity", "Mozilla", "Google", "Adobe", "AMD", "NVIDIA", "Intel", "Temp", "webviewdata", "Apple", "Sun" };
            for (int i = 0; i < skip.Length; i++)
            {
                if (name.StartsWith(skip[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string GetStr(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : "";
        }

        private static long GetLong(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToInt64(v) : 0L;
        }

        private static bool GetBool(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v is bool && (bool)v;
        }

        private static List<object> GetList(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) ? (v as List<object>) : null;
        }
    }
}
