using System;
using System.Collections.Generic;
using System.IO;
using AetherSave.Core;

namespace AetherSave.Core
{
    /// <summary>
    /// Loads community-extensible JSON game schemas from profiles/*.json and auto-discovers installed game saves on the PC.
    /// </summary>
    public static class ProfileManager
    {
        public static List<GameProfile> LoadProfiles(string profilesDir)
        {
            List<GameProfile> list = new List<GameProfile>();
            if (!Directory.Exists(profilesDir)) return list;

            string[] files = Directory.GetFiles(profilesDir, "*.json");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < files.Length; i++)
            {
                try
                {
                    Dictionary<string, object> d = JsonLite.Parse(File.ReadAllText(files[i])) as Dictionary<string, object>;
                    if (d == null) continue;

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

                    if (!string.IsNullOrEmpty(p.Id))
                        list.Add(p);
                }
                catch { }
            }
            return list;
        }

        public static List<Dictionary<string, object>> AutoDiscoverLocalSaves(List<GameProfile> profiles)
        {
            List<Dictionary<string, object>> discovered = new List<Dictionary<string, object>>();

            // 1. Scan known profile save directories
            for (int i = 0; i < profiles.Count; i++)
            {
                GameProfile p = profiles[i];
                for (int s = 0; s < p.SavePaths.Count; s++)
                {
                    string expanded = Environment.ExpandEnvironmentVariables(p.SavePaths[s]);
                    if (!Directory.Exists(expanded)) continue;

                    string pattern = string.IsNullOrEmpty(p.FilePattern) ? "*.*" : p.FilePattern;
                    try
                    {
                        string[] files = Directory.GetFiles(expanded, pattern, SearchOption.AllDirectories);
                        for (int f = 0; f < Math.Min(files.Length, 15); f++)
                        {
                            FileInfo fi = new FileInfo(files[f]);
                            Dictionary<string, object> hit = new Dictionary<string, object>();
                            hit["profileId"] = p.Id;
                            hit["gameTitle"] = p.Title;
                            hit["engine"] = p.Engine;
                            hit["filePath"] = fi.FullName;
                            hit["fileName"] = fi.Name;
                            hit["folderPath"] = expanded;
                            hit["lastModified"] = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
                            hit["sizeBytes"] = fi.Length;
                            discovered.Add(hit);
                        }
                    }
                    catch { }
                }
            }

            // 2. Heuristic scan of %UserProfile%\AppData\LocalLow for any Unity .es3 or .json saves!
            try
            {
                string localLow = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
                if (Directory.Exists(localLow))
                {
                    string[] studios = Directory.GetDirectories(localLow);
                    for (int st = 0; st < Math.Min(studios.Length, 40); st++)
                    {
                        string studioName = Path.GetFileName(studios[st]);
                        if (studioName.StartsWith("Microsoft") || studioName.StartsWith("Unity") || studioName.StartsWith("Mozilla") || studioName.StartsWith("Google") || studioName.StartsWith("Adobe"))
                            continue;
                        try
                        {
                            string[] es3Files = Directory.GetFiles(studios[st], "*.es3", SearchOption.AllDirectories);
                            for (int f = 0; f < Math.Min(es3Files.Length, 4); f++)
                            {
                                FileInfo fi = new FileInfo(es3Files[f]);
                                Dictionary<string, object> hit = new Dictionary<string, object>();
                                hit["profileId"] = fi.FullName.IndexOf("semiwork\\Repo", StringComparison.OrdinalIgnoreCase) >= 0 ? "repo" : "unity-es3-universal";
                                hit["gameTitle"] = studioName + " (Unity ES3)";
                                hit["engine"] = "Unity (Easy Save 3)";
                                hit["filePath"] = fi.FullName;
                                hit["fileName"] = fi.Name;
                                hit["folderPath"] = fi.DirectoryName;
                                hit["lastModified"] = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
                                hit["sizeBytes"] = fi.Length;
                                discovered.Add(hit);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            return discovered;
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
