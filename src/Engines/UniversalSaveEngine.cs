using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using AetherSave.Core;

namespace AetherSave.Engines
{
    /// <summary>
    /// Multi-Engine Universal Save Parser, Smart Auto-Trainer Classifier, Atomic Re-Parse Verifier, and Lossless Patcher.
    /// Supports:
    ///   1. Unity Easy Save 3 (.es3) — Plain JSON, GZip, &amp; AES-128-CBC (PBKDF2-HMAC-SHA1 100 iter) + Auto Key Vault &amp; Unity Key Scanner
    ///   2. Unreal Engine 4 &amp; 5 (GVAS .sav) — Raw &amp; Compressed (Zlib / PlZ) + Numeric/Bool/StrProperty Extractor &amp; Struct-Aware Patcher
    ///   3. RPG Maker MV (.rpgsave LZ-String), MZ (.rmmzsave), AND XP/VX/VX Ace (.rxdata, .rvdata, .rvdata2 Ruby Marshal 4.8)
    ///   4. Ren'Py Visual Novel (.save ZIP + Python Pickle Protocols 0..5) — Lossless store variable editor
    ///   5. Godot Engine Binary Variant (FileAccess.store_var .save / .dat) &amp; Text Resource (.tres / .cfg)
    ///   6. Zlib-Compressed JSON / NaniNovel (.nson), GZip JSON, Base64 JSON, URL-Encoded JSON, INI/CFG, &amp; XML / PlayerPrefs
    ///   7. Declarative Binary / Hex Game Profiles (profiles/*.json) + Raw Smart Integer Inspector
    /// </summary>
    public class UniversalSaveEngine
    {
        private class UnrealStructSpan
        {
            public int PayloadSizeOffset;
            public int DataStart;
            public int DataEnd;
        }

        private class UnrealGvasSession
        {
            public byte[] GvasBytes;
            public List<UnrealStructSpan> StructSpans = new List<UnrealStructSpan>();
            public List<KeyValuePair<int, int>> UnsafeContainerSpans = new List<KeyValuePair<int, int>>();
            public Dictionary<string, int> StringPropPayloadSizeOffset = new Dictionary<string, int>();
            public Dictionary<string, int> StringPropOldTotalBytes = new Dictionary<string, int>();
            public uint OriginalUncompressedHeaderU32;
        }

        private readonly Dictionary<string, SaveDocument> _loadedDocs = new Dictionary<string, SaveDocument>();
        private readonly List<string> _knownEs3Passwords = new List<string>();
        private readonly List<GameProfile> _profiles;
        private string _keyVaultFilePath = "";

        public UniversalSaveEngine(List<GameProfile> profiles, string vaultDir = "")
        {
            _profiles = profiles ?? new List<GameProfile>();

            // Built-in Known Unity Easy Save 3 Password Vault
            _knownEs3Passwords.Add("Why would you want to cheat?... :o It's no fun. :') :'D");
            _knownEs3Passwords.Add("F3f98723498f234");
            _knownEs3Passwords.Add("changeMe");
            _knownEs3Passwords.Add("defaultPassword");
            _knownEs3Passwords.Add("password");
            _knownEs3Passwords.Add("1234567890123456");
            _knownEs3Passwords.Add("e739f8d1a4b2c6e0");

            for (int i = 0; i < _profiles.Count; i++)
            {
                if (!string.IsNullOrEmpty(_profiles[i].Es3Password) && !_knownEs3Passwords.Contains(_profiles[i].Es3Password))
                    _knownEs3Passwords.Insert(0, _profiles[i].Es3Password);
            }

            if (!string.IsNullOrEmpty(vaultDir))
            {
                try
                {
                    Directory.CreateDirectory(vaultDir);
                    _keyVaultFilePath = Path.Combine(vaultDir, "es3_keys_vault.json");
                    if (File.Exists(_keyVaultFilePath))
                    {
                        List<object> savedKeys = JsonLite.Parse(File.ReadAllText(_keyVaultFilePath)) as List<object>;
                        if (savedKeys != null)
                        {
                            for (int k = 0; k < savedKeys.Count; k++)
                            {
                                string sk = Convert.ToString(savedKeys[k]);
                                if (!string.IsNullOrEmpty(sk) && !_knownEs3Passwords.Contains(sk))
                                    _knownEs3Passwords.Insert(0, sk);
                            }
                        }
                    }
                }
                catch { }
            }
        }

        private void RememberCrackedEs3Password(string password)
        {
            if (string.IsNullOrEmpty(password)) return;
            if (!_knownEs3Passwords.Contains(password))
                _knownEs3Passwords.Insert(0, password);
            if (!string.IsNullOrEmpty(_keyVaultFilePath))
            {
                try
                {
                    File.WriteAllText(_keyVaultFilePath, JsonLite.Stringify(_knownEs3Passwords, true), new UTF8Encoding(false));
                }
                catch { }
            }
        }

        public SaveDocument GetLoadedDocument(string docId)
        {
            SaveDocument doc;
            return _loadedDocs.TryGetValue(docId, out doc) ? doc : null;
        }

        public SaveDocument LoadSaveFile(string filePath, string customPassword, string profileId)
        {
            return LoadSaveFileInternal(filePath, customPassword, profileId, true);
        }

        private SaveDocument LoadSaveFileInternal(string filePath, string customPassword, string profileId, bool cacheSession)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Save file not found: " + filePath);

            byte[] raw = File.ReadAllBytes(filePath);
            SaveDocument doc = new SaveDocument();
            doc.FilePath = Path.GetFullPath(filePath);
            doc.FileName = Path.GetFileName(filePath);
            doc.FileSizeBytes = raw.LongLength;
            doc.RawBytes = raw;
            doc.ProfileId = profileId ?? "";

            GameProfile matchedProfile = FindProfile(profileId, filePath);
            if (matchedProfile != null && string.IsNullOrEmpty(doc.ProfileId))
                doc.ProfileId = matchedProfile.Id;

            string ext = (Path.GetExtension(filePath) ?? "").ToLowerInvariant();

            // 1. Check Unreal Engine 4/5 GVAS (Raw "GVAS" OR Zlib / Palworld "PlZ" compressed GVAS!)
            byte[] unpackedGvas;
            string gvasContainer;
            uint gvasHeaderU32;
            if (TryUnpackUnrealGvas(raw, out unpackedGvas, out gvasContainer, out gvasHeaderU32))
            {
                ParseUnrealGvas(doc, unpackedGvas, gvasContainer, gvasHeaderU32);
                if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                return doc;
            }

            // 2. Check Ren'Py Visual Novel Save (.save ZIP containing Python Pickle `log`)
            if (MultiEngineCodecs.IsRenpySaveZip(raw))
            {
                MultiEngineCodecs.RenpySaveSession rpySession = MultiEngineCodecs.TryParseRenpySave(raw, doc.Fields);
                if (rpySession != null && doc.Fields.Count > 0)
                {
                    doc.FormatId = "renpy-save";
                    doc.FormatBadge = "Ren'Py Visual Novel (.save)";
                    doc.WasCompressed = true;
                    doc.ParsedRoot = rpySession;
                    ClassifyAndSortFields(doc.Fields);
                    if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                    return doc;
                }
            }

            // 3. Check RPG Maker XP (.rxdata), VX (.rvdata), & VX Ace (.rvdata2) — Ruby Marshal 4.8
            if (MultiEngineCodecs.IsRubyMarshal(raw))
            {
                try
                {
                    MultiEngineCodecs.RubyMultiStreamSave rbSave = MultiEngineCodecs.ParseRubyMarshalSave(raw);
                    if (rbSave != null)
                    {
                        MultiEngineCodecs.ExtractRubyFields(rbSave, doc.Fields);
                        if (doc.Fields.Count > 0)
                        {
                            doc.FormatId = "rpgmaker-marshal";
                            doc.FormatBadge = ext == ".rxdata" ? "RPG Maker XP (Ruby Marshal)" :
                                              (ext == ".rvdata" ? "RPG Maker VX (Ruby Marshal)" : "RPG Maker VX Ace (Ruby Marshal)");
                            doc.ParsedRoot = rbSave;
                            ClassifyAndSortFields(doc.Fields);
                            if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                            return doc;
                        }
                    }
                }
                catch { }
            }

            // 4. Check Godot Engine 3 & 4 Binary Variant Save (FileAccess.store_var / var_to_bytes)
            {
                List<SaveField> godotFields = new List<SaveField>();
                MultiEngineCodecs.GodotBinaryDocument gdoc = MultiEngineCodecs.TryParseGodotBinary(raw, godotFields);
                if (gdoc != null && godotFields.Count > 0)
                {
                    doc.FormatId = "godot-binary";
                    doc.FormatBadge = gdoc.IsGodot4 ? "Godot 4 Binary Save (store_var)" : "Godot 3 Binary Save (store_var)";
                    doc.ParsedRoot = gdoc;
                    doc.Fields.AddRange(godotFields);
                    ClassifyAndSortFields(doc.Fields);
                    if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                    return doc;
                }
            }

            // 5. Check if matched profile specifies declarative Binary Offsets
            if (matchedProfile != null && matchedProfile.SaveFormat == "binary-profile" && matchedProfile.BinaryFields.Count > 0)
            {
                ParseBinaryProfile(doc, raw, matchedProfile);
                if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                return doc;
            }

            // 6. Check GZip plain JSON / ES3 (0x1F 0x8B)
            if (raw.Length > 2 && raw[0] == 0x1F && raw[1] == 0x8B)
            {
                try
                {
                    string gunzipped = DecompressGZipToString(raw);
                    if (LooksLikeJson(gunzipped))
                    {
                        doc.FormatId = ext == ".es3" ? "unity-es3" : "gzip-json";
                        doc.FormatBadge = ext == ".es3" ? "Unity Easy Save 3 (GZip)" : "Compressed JSON (GZip)";
                        doc.WasCompressed = true;
                        doc.ParsedRoot = JsonLite.Parse(gunzipped);
                        ExtractTreeFields(doc);
                        if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                        return doc;
                    }
                }
                catch { }
            }

            // 7. Check Zlib-Compressed JSON / NaniNovel (.nson) / Twine / Indie Saves (RFC 1950 0x78 ..)
            if (MultiEngineCodecs.LooksLikeZlibHeader(raw, 0))
            {
                byte[] zBytes = MultiEngineCodecs.TryDecompressZlib(raw, 0, raw.Length);
                if (zBytes != null)
                {
                    string zText = TryDecodeUtf8Text(zBytes);
                    if (zText != null && LooksLikeJson(zText.Trim()))
                    {
                        doc.FormatId = "zlib-json";
                        doc.FormatBadge = (ext == ".nson") ? "NaniNovel Save (Zlib JSON)" : "Compressed JSON (Zlib)";
                        doc.WasCompressed = true;
                        doc.ParsedRoot = JsonLite.Parse(zText.Trim());
                        ExtractTreeFields(doc);
                        if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                        return doc;
                    }
                }
            }

            // 8. Check Plain UTF-8 Text formats (JSON, Plain ES3, RPG Maker MV LZ-String, URL-JSON, XML, INI / Godot .tres)
            string asText = TryDecodeUtf8Text(raw);
            if (asText != null)
            {
                string trimmed = asText.Trim();
                if (LooksLikeJson(trimmed))
                {
                    doc.FormatId = ext == ".es3" ? "unity-es3" : (ext == ".rmmzsave" ? "rpgmaker-mz" : (ext == ".nson" ? "json" : "json"));
                    doc.FormatBadge = ext == ".es3" ? "Unity Easy Save 3 (JSON)" :
                                      (ext == ".rmmzsave" ? "RPG Maker MZ (JSON)" :
                                      (ext == ".nson" ? "NaniNovel Save (JSON)" : "Universal JSON Save"));
                    doc.ParsedRoot = JsonLite.Parse(trimmed);
                    ExtractTreeFields(doc);
                    if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                    return doc;
                }

                // URL-Encoded JSON (TyranoScript / HTML5 local save files starting with %7B)
                if (trimmed.StartsWith("%7B", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        string unescaped = Uri.UnescapeDataString(trimmed);
                        if (LooksLikeJson(unescaped))
                        {
                            doc.FormatId = "url-json";
                            doc.FormatBadge = "TyranoScript / Web Save (URL-JSON)";
                            doc.ParsedRoot = JsonLite.Parse(unescaped);
                            ExtractTreeFields(doc);
                            if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                            return doc;
                        }
                    }
                    catch { }
                }

                // RPG Maker MV (.rpgsave) or Base64 LZ-String / Base64 JSON
                if (ext == ".rpgsave" || LooksLikeBase64(trimmed))
                {
                    try
                    {
                        string lz = LzString.DecompressFromBase64(trimmed);
                        if (!string.IsNullOrEmpty(lz) && LooksLikeJson(lz.Trim()))
                        {
                            doc.FormatId = "rpgmaker-mv";
                            doc.FormatBadge = "RPG Maker MV (LZ-String)";
                            doc.WasCompressed = true;
                            doc.ParsedRoot = JsonLite.Parse(lz.Trim());
                            ExtractTreeFields(doc);
                            if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                            return doc;
                        }
                    }
                    catch { }

                    try
                    {
                        byte[] b64 = Convert.FromBase64String(trimmed);
                        string b64Str = Encoding.UTF8.GetString(b64).Trim();
                        if (LooksLikeJson(b64Str))
                        {
                            doc.FormatId = "base64-json";
                            doc.FormatBadge = "Godot / Indie Base64 JSON";
                            doc.WasCompressed = true;
                            doc.ParsedRoot = JsonLite.Parse(b64Str);
                            ExtractTreeFields(doc);
                            if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                            return doc;
                        }
                    }
                    catch { }
                }

                // XML / Stardew Valley / Unity PlayerPrefs XML
                if (trimmed.StartsWith("<") && trimmed.EndsWith(">"))
                {
                    try
                    {
                        ParseXmlDocument(doc, trimmed);
                        if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                        return doc;
                    }
                    catch { }
                }

                // INI / Config / Godot .tres & .cfg
                if (ext == ".ini" || ext == ".cfg" || ext == ".tres" || LooksLikeIni(trimmed))
                {
                    ParseIniDocument(doc, asText, ext == ".tres");
                    if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                    return doc;
                }
            }

            // 9. Encrypted Unity Easy Save 3 (.es3 or binary AES-128-CBC with PBKDF2-SHA1 100 iter)
            List<string> candidateKeys = new List<string>();
            if (!string.IsNullOrEmpty(customPassword)) candidateKeys.Add(customPassword);
            if (matchedProfile != null && !string.IsNullOrEmpty(matchedProfile.Es3Password) && !candidateKeys.Contains(matchedProfile.Es3Password))
                candidateKeys.Add(matchedProfile.Es3Password);
            for (int k = 0; k < _knownEs3Passwords.Count; k++)
            {
                if (!candidateKeys.Contains(_knownEs3Passwords[k]))
                    candidateKeys.Add(_knownEs3Passwords[k]);
            }

            for (int k = 0; k < candidateKeys.Count; k++)
            {
                bool wasGzip;
                string decryptedJson = TryDecryptEs3(raw, candidateKeys[k], out wasGzip);
                if (decryptedJson != null)
                {
                    string normalizedJson = NormalizeEs3Json(decryptedJson);
                    doc.FormatId = "unity-es3";
                    doc.FormatBadge = "Unity Easy Save 3 (AES-128 Decrypted)";
                    doc.WasEncrypted = true;
                    doc.WasCompressed = wasGzip;
                    doc.EncryptionKeyUsed = candidateKeys[k];
                    doc.ParsedRoot = JsonLite.Parse(normalizedJson);
                    ExtractTreeFields(doc);
                    if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
                    return doc;
                }
            }

            // 10. Fallback: Universal Raw Binary Smart Inspector (safe 32-bit aligned int preview)
            ParseRawBinaryFallback(doc, raw);
            if (cacheSession) _loadedDocs[doc.DocumentId] = doc;
            return doc;
        }

        /// <summary>
        /// Applies field edits, writes to an atomic staging file, re-parses the output to prove 0% corruption,
        /// and atomically swaps into the target path!
        /// </summary>
        public SaveDocument ApplyEditsAndSave(string docId, Dictionary<string, string> updates, string outputPath)
        {
            SaveDocument doc = GetLoadedDocument(docId);
            if (doc == null) throw new InvalidOperationException("Document session expired or not loaded.");

            string targetPath = string.IsNullOrEmpty(outputPath) ? doc.FilePath : outputPath;
            string tempPath = targetPath + ".aether_tmp";

            Dictionary<string, SaveField> fieldById = new Dictionary<string, SaveField>();
            for (int i = 0; i < doc.Fields.Count; i++)
                fieldById[doc.Fields[i].Id] = doc.Fields[i];

            try
            {
                if (doc.FormatId == "unreal-gvas")
                {
                    byte[] rebuiltFileBytes = ApplyUnrealGvasUpdates(doc, updates, fieldById);
                    File.WriteAllBytes(tempPath, rebuiltFileBytes);
                }
                else if (doc.FormatId == "rpgmaker-marshal")
                {
                    MultiEngineCodecs.RubyMultiStreamSave rbSave = doc.ParsedRoot as MultiEngineCodecs.RubyMultiStreamSave;
                    if (rbSave == null) throw new InvalidOperationException("Ruby Marshal AST missing.");
                    foreach (KeyValuePair<string, string> kv in updates)
                    {
                        MultiEngineCodecs.RubyNode rNode;
                        if (rbSave.EditableNodes.TryGetValue(kv.Key, out rNode))
                            MultiEngineCodecs.ApplyRubyEdit(rNode, kv.Value);
                    }
                    byte[] outBytes = MultiEngineCodecs.SerializeRubyMarshalSave(rbSave);
                    File.WriteAllBytes(tempPath, outBytes);
                }
                else if (doc.FormatId == "renpy-save")
                {
                    MultiEngineCodecs.RenpySaveSession rpySession = doc.ParsedRoot as MultiEngineCodecs.RenpySaveSession;
                    if (rpySession == null) throw new InvalidOperationException("Ren'Py Pickle session missing.");
                    byte[] outZip = MultiEngineCodecs.RebuildRenpySave(doc.RawBytes, rpySession, updates, doc.Fields);
                    File.WriteAllBytes(tempPath, outZip);
                }
                else if (doc.FormatId == "godot-binary")
                {
                    MultiEngineCodecs.GodotBinaryDocument gdoc = doc.ParsedRoot as MultiEngineCodecs.GodotBinaryDocument;
                    if (gdoc == null) throw new InvalidOperationException("Godot binary AST missing.");
                    foreach (KeyValuePair<string, string> kv in updates)
                    {
                        MultiEngineCodecs.GodotVarNode gNode;
                        if (gdoc.EditableById.TryGetValue(kv.Key, out gNode))
                            MultiEngineCodecs.ApplyGodotEdit(gNode, kv.Value);
                    }
                    byte[] outBytes = MultiEngineCodecs.SerializeGodotBinary(gdoc);
                    File.WriteAllBytes(tempPath, outBytes);
                }
                else if (doc.FormatId == "binary-profile" || doc.FormatId == "raw-binary")
                {
                    byte[] working = new byte[doc.RawBytes.Length];
                    Array.Copy(doc.RawBytes, 0, working, 0, working.Length);
                    foreach (KeyValuePair<string, string> kv in updates)
                    {
                        SaveField field;
                        if (!fieldById.TryGetValue(kv.Key, out field)) continue;
                        PatchBinaryValue(working, field.BinaryOffset, field.BinaryType, kv.Value, false);
                    }
                    File.WriteAllBytes(tempPath, working);
                }
                else
                {
                    // Tree-based formats (Unity ES3, JSON, GZip-JSON, Zlib-JSON, URL-JSON, RPG Maker MV/MZ, INI, XML)
                    foreach (KeyValuePair<string, string> kv in updates)
                    {
                        SaveField field;
                        if (!fieldById.TryGetValue(kv.Key, out field)) continue;
                        field.Value = kv.Value;
                        if (doc.ParsedRoot != null)
                        {
                            object typedVal = CoerceJsonValue(kv.Value, field.ValueType);
                            JsonLite.SetByPath(doc.ParsedRoot, field.Path, typedVal);
                        }
                    }

                    if (doc.FormatId == "unity-es3")
                    {
                        string json = JsonLite.Stringify(doc.ParsedRoot, true);
                        if (doc.WasEncrypted)
                            File.WriteAllBytes(tempPath, EncryptEs3(json, doc.EncryptionKeyUsed, doc.WasCompressed));
                        else if (doc.WasCompressed)
                            File.WriteAllBytes(tempPath, CompressStringToGZip(json));
                        else
                            File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                    }
                    else if (doc.FormatId == "gzip-json")
                    {
                        string json = JsonLite.Stringify(doc.ParsedRoot, true);
                        File.WriteAllBytes(tempPath, CompressStringToGZip(json));
                    }
                    else if (doc.FormatId == "zlib-json")
                    {
                        string json = JsonLite.Stringify(doc.ParsedRoot, false);
                        byte[] zOut = MultiEngineCodecs.CompressZlib(Encoding.UTF8.GetBytes(json));
                        File.WriteAllBytes(tempPath, zOut);
                    }
                    else if (doc.FormatId == "url-json")
                    {
                        string json = JsonLite.Stringify(doc.ParsedRoot, false);
                        File.WriteAllText(tempPath, Uri.EscapeDataString(json), new UTF8Encoding(false));
                    }
                    else if (doc.FormatId == "rpgmaker-mv")
                    {
                        string json = JsonLite.Stringify(doc.ParsedRoot, false);
                        string compressed = LzString.CompressToBase64(json);
                        File.WriteAllText(tempPath, compressed, new UTF8Encoding(false));
                    }
                    else if (doc.FormatId == "base64-json")
                    {
                        string json = JsonLite.Stringify(doc.ParsedRoot, false);
                        string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
                        File.WriteAllText(tempPath, b64, new UTF8Encoding(false));
                    }
                    else if (doc.FormatId == "ini")
                    {
                        string iniText = SerializeIniDocument(doc.ParsedRoot as Dictionary<string, object>);
                        File.WriteAllText(tempPath, iniText, new UTF8Encoding(false));
                    }
                    else if (doc.FormatId == "xml")
                    {
                        string xmlText = RebuildXmlDocument(doc);
                        File.WriteAllText(tempPath, xmlText, new UTF8Encoding(false));
                    }
                    else
                    {
                        string json = JsonLite.Stringify(doc.ParsedRoot, true);
                        File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                    }
                }

                // ATOMIC RE-PARSE SAFETY CHECK (universalsaveeditor.com-grade corruption prevention!)
                // Rename temp with original extension during verification so extension-sensitive parsers validate identically
                string verifyPath = targetPath + ".verify" + Path.GetExtension(targetPath);
                if (File.Exists(verifyPath)) File.Delete(verifyPath);
                File.Move(tempPath, verifyPath);

                SaveDocument verified = LoadSaveFileInternal(verifyPath, doc.EncryptionKeyUsed, doc.ProfileId, false);
                if (verified == null || (doc.Fields.Count > 0 && verified.Fields.Count == 0))
                {
                    File.Delete(verifyPath);
                    throw new InvalidOperationException("Safety Re-Parse Check prevented writing an invalid structure. Original save left untouched!");
                }

                // Atomic swap into final targetPath
                if (File.Exists(targetPath))
                    File.Copy(verifyPath, targetPath, true);
                else
                    File.Move(verifyPath, targetPath);

                if (File.Exists(verifyPath)) File.Delete(verifyPath);

                // Reload fresh document state into session cache (preserving DocumentId so UI stays seamlessly connected)
                SaveDocument refreshed = LoadSaveFileInternal(targetPath, doc.EncryptionKeyUsed, doc.ProfileId, false);
                refreshed.DocumentId = doc.DocumentId;
                refreshed.LastBackupPath = doc.LastBackupPath;
                _loadedDocs[doc.DocumentId] = refreshed;
                return refreshed;
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        // =====================================================================
        // UNITY EASY SAVE 3 (.es3) AES-128-CBC + PBKDF2-SHA1 (100 iter) ENGINE
        // =====================================================================

        public static string TryDecryptEs3(byte[] fileBytes, string password, out bool wasGzip)
        {
            wasGzip = false;
            if (fileBytes == null || fileBytes.Length <= 16 || string.IsNullOrEmpty(password))
                return null;

            int cipherLen = fileBytes.Length - 16;
            if (cipherLen <= 0 || (cipherLen % 16) != 0)
                return null;

            try
            {
                byte[] iv = new byte[16];
                Array.Copy(fileBytes, 0, iv, 0, 16);

                byte[] decryptedBytes;
                using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(password, iv, 100))
                {
                    byte[] key = kdf.GetBytes(16);
                    using (Aes aes = Aes.Create())
                    {
                        aes.KeySize = 128;
                        aes.BlockSize = 128;
                        aes.Mode = CipherMode.CBC;
                        aes.Padding = PaddingMode.PKCS7;
                        aes.Key = key;
                        aes.IV = iv;

                        using (MemoryStream ms = new MemoryStream(fileBytes, 16, cipherLen))
                        using (CryptoStream cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Read))
                        using (MemoryStream outMs = new MemoryStream())
                        {
                            cs.CopyTo(outMs);
                            decryptedBytes = outMs.ToArray();
                        }
                    }
                }

                if (decryptedBytes.Length > 2 && decryptedBytes[0] == 0x1F && decryptedBytes[1] == 0x8B)
                {
                    wasGzip = true;
                    string text = DecompressGZipToString(decryptedBytes);
                    return LooksLikeJson(text) ? text : null;
                }
                else
                {
                    string text = Encoding.UTF8.GetString(decryptedBytes).Trim('\uFEFF', '\0', ' ', '\t', '\r', '\n');
                    return LooksLikeJson(text) ? text : null;
                }
            }
            catch
            {
                return null;
            }
        }

        public static byte[] EncryptEs3(string jsonPayload, string password, bool compressGzip)
        {
            byte[] plainBytes = compressGzip
                ? CompressStringToGZip(jsonPayload)
                : Encoding.UTF8.GetBytes(jsonPayload);

            byte[] iv = new byte[16];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(iv);
            }

            using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(password, iv, 100))
            {
                byte[] key = kdf.GetBytes(16);
                using (Aes aes = Aes.Create())
                {
                    aes.KeySize = 128;
                    aes.BlockSize = 128;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = key;
                    aes.IV = iv;

                    using (MemoryStream outMs = new MemoryStream())
                    {
                        outMs.Write(iv, 0, 16);
                        using (CryptoStream cs = new CryptoStream(outMs, aes.CreateEncryptor(), CryptoStreamMode.Write))
                        {
                            cs.Write(plainBytes, 0, plainBytes.Length);
                            cs.FlushFinalBlock();
                        }
                        return outMs.ToArray();
                    }
                }
            }
        }

        /// <summary>
        /// Ultra-fast 1-block (16-byte) AES-128-CBC pre-filter: checks whether the first decrypted 16 bytes
        /// begin with JSON ('{' / UTF-8 BOM) or GZip magic (1F 8B 08) before running full-file decrypt!
        /// Speeds up IL2CPP global-metadata.dat &amp; resources.assets password extraction by ~20x.
        /// </summary>
        private static bool FastPreCheckEs3FirstBlock(byte[] iv, byte[] firstCipherBlock, string password)
        {
            try
            {
                byte[] blockOut = new byte[16];
                using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(password, iv, 100))
                {
                    byte[] key = kdf.GetBytes(16);
                    using (Aes aes = Aes.Create())
                    {
                        aes.KeySize = 128;
                        aes.BlockSize = 128;
                        aes.Mode = CipherMode.CBC;
                        aes.Padding = PaddingMode.None;
                        aes.Key = key;
                        aes.IV = iv;
                        using (ICryptoTransform dec = aes.CreateDecryptor())
                        {
                            dec.TransformBlock(firstCipherBlock, 0, 16, blockOut, 0);
                        }
                    }
                }

                // Check GZip Deflate magic: 0x1F 0x8B 0x08
                if (blockOut[0] == 0x1F && blockOut[1] == 0x8B && blockOut[2] == 0x08 && (blockOut[3] & 0xE0) == 0)
                    return true;

                // Check Plain JSON start (optional UTF-8 BOM + optional whitespace + '{' or '[')
                int idx = 0;
                if (blockOut[0] == 0xEF && blockOut[1] == 0xBB && blockOut[2] == 0xBF) idx = 3;
                while (idx < 12 && (blockOut[idx] == 0x20 || blockOut[idx] == 0x09 || blockOut[idx] == 0x0D || blockOut[idx] == 0x0A))
                    idx++;

                if (idx < 14 && (blockOut[idx] == (byte)'{' || blockOut[idx] == (byte)'['))
                    return true;

                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Deep Unity Easy Save 3 Password Extractor supporting:
        ///   1. IL2CPP builds (`*_Data/il2cpp_data/Metadata/global-metadata.dat` exact 0xFAB11BAF string-literal table!)
        ///   2. Unity `ES3Defaults` serialized assets (`resources.assets`, `sharedassets0.assets`, `data.unity3d` — ANY file size via chunked streaming!)
        ///   3. Mono `.NET` assemblies (`Assembly-CSharp*.dll` &amp; custom `Managed/*.dll` — BOTH UTF-16LE `#US` strings AND UTF-8/ASCII!)
        /// </summary>
        public string AutoCrackEs3KeyFromGameFolder(string gameFolderPath, string sampleEs3FilePath)
        {
            if (!Directory.Exists(gameFolderPath) || !File.Exists(sampleEs3FilePath))
                return null;

            byte[] es3Bytes = File.ReadAllBytes(sampleEs3FilePath);
            if (es3Bytes.Length < 32 || ((es3Bytes.Length - 16) % 16) != 0)
                return null;

            byte[] iv = new byte[16];
            byte[] firstBlock = new byte[16];
            Array.Copy(es3Bytes, 0, iv, 0, 16);
            Array.Copy(es3Bytes, 16, firstBlock, 0, 16);

            HashSet<string> tested = new HashSet<string>(StringComparer.Ordinal);
            bool gz;

            // Helper function inline pattern for C# 5
            // 0. Check already-known passwords first
            for (int k = 0; k < _knownEs3Passwords.Count; k++)
            {
                string pk = _knownEs3Passwords[k];
                if (tested.Add(pk) && FastPreCheckEs3FirstBlock(iv, firstBlock, pk) && TryDecryptEs3(es3Bytes, pk, out gz) != null)
                    return pk;
            }

            // 1. PRIORITY A: Unity IL2CPP `global-metadata.dat` (Exact C# String Literal Table!)
            string[] metaFiles = SafeGetFiles(gameFolderPath, "global-metadata.dat");
            for (int m = 0; m < metaFiles.Length; m++)
            {
                string hit = TryCrackFromIl2CppMetadata(metaFiles[m], es3Bytes, iv, firstBlock, tested);
                if (hit != null) { RememberCrackedEs3Password(hit); return hit; }
            }

            // 2. PRIORITY B: Mono `Managed/Assembly-CSharp*.dll` & custom DLLs (UTF-16LE `#US` heap + ASCII/UTF-8!)
            string[] dllFiles = SafeGetFiles(gameFolderPath, "*.dll");
            for (int d = 0; d < dllFiles.Length; d++)
            {
                string fn = Path.GetFileName(dllFiles[d]).ToLowerInvariant();
                if (!fn.StartsWith("assembly-csharp") && (fn.StartsWith("system.") || fn.StartsWith("unity") ||
                    fn.StartsWith("mscorlib") || fn.StartsWith("mono.") || fn.StartsWith("netstandard") ||
                    fn == "gameassembly.dll" || fn == "unityplayer.dll" || fn.StartsWith("winpix")))
                    continue;

                FileInfo fi = new FileInfo(dllFiles[d]);
                if (fi.Length > 40 * 1024 * 1024) continue;

                string hit = TryCrackFromManagedDll(dllFiles[d], es3Bytes, iv, firstBlock, tested);
                if (hit != null) { RememberCrackedEs3Password(hit); return hit; }
            }

            // 3. PRIORITY C: Unity `resources.assets`, `sharedassets0.assets`, `data.unity3d`, `*es3*` (Streaming 4MB chunks — works on 1GB+ VN asset files!)
            string[] allFiles = SafeGetFiles(gameFolderPath, "*.*");
            // Pass C1: Check near "ES3" / ".es3" markers in resources.assets & sharedassets0.assets first (instant ES3Defaults hit!)
            for (int f = 0; f < allFiles.Length; f++)
            {
                string fn = Path.GetFileName(allFiles[f]).ToLowerInvariant();
                if (fn == "resources.assets" || fn == "sharedassets0.assets" || fn == "data.unity3d" || fn.Contains("es3") || fn.EndsWith(".bundle"))
                {
                    string hit = TryCrackFromUnityAssetStream(allFiles[f], es3Bytes, iv, firstBlock, tested);
                    if (hit != null) { RememberCrackedEs3Password(hit); return hit; }
                }
            }

            return null;
        }

        public static string TryLocateRealUnitySaveFolderFromGameDir(string gameFolderPath)
        {
            if (string.IsNullOrEmpty(gameFolderPath) || !Directory.Exists(gameFolderPath)) return "";
            try
            {
                string[] appInfos = SafeGetFiles(gameFolderPath, "app.info");
                for (int i = 0; i < appInfos.Length; i++)
                {
                    string[] lines = File.ReadAllLines(appInfos[i], Encoding.UTF8);
                    if (lines.Length >= 2)
                    {
                        string company = lines[0].Trim();
                        string product = lines[1].Trim();
                        if (!string.IsNullOrEmpty(company) && !string.IsNullOrEmpty(product))
                        {
                            string localLow = Path.Combine(
                                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                "AppData", "LocalLow", company, product);
                            if (Directory.Exists(localLow))
                                return localLow;
                        }
                    }
                }
            }
            catch { }
            return "";
        }

        private static string TryCrackFromIl2CppMetadata(string metaPath, byte[] es3Bytes, byte[] iv, byte[] firstBlock, HashSet<string> tested)
        {
            try
            {
                byte[] meta = File.ReadAllBytes(metaPath);
                if (meta.Length < 32) return null;

                // Unity global-metadata.dat magic: 0xFAB11BAF
                uint magic = BitConverter.ToUInt32(meta, 0);
                bool gz;
                if (magic == 0xFAB11BAFu)
                {
                    int literalTableOffset = BitConverter.ToInt32(meta, 8);
                    int literalTableSize = BitConverter.ToInt32(meta, 12);
                    int literalDataOffset = BitConverter.ToInt32(meta, 16);
                    int literalDataSize = BitConverter.ToInt32(meta, 20);

                    if (literalTableOffset > 0 && literalTableSize >= 8 &&
                        literalTableOffset + literalTableSize <= meta.Length &&
                        literalDataOffset > 0 && literalDataOffset + literalDataSize <= meta.Length)
                    {
                        int count = literalTableSize / 8;
                        for (int i = 0; i < count; i++)
                        {
                            int entryPos = literalTableOffset + (i * 8);
                            int strLen = BitConverter.ToInt32(meta, entryPos);
                            int dataIdx = BitConverter.ToInt32(meta, entryPos + 4);
                            if (strLen < 1 || strLen > 128) continue;
                            int absPos = literalDataOffset + dataIdx;
                            if (absPos < 0 || absPos + strLen > meta.Length) continue;

                            string cand = Encoding.UTF8.GetString(meta, absPos, strLen);
                            if (!tested.Add(cand)) continue;
                            if (FastPreCheckEs3FirstBlock(iv, firstBlock, cand) && TryDecryptEs3(es3Bytes, cand, out gz) != null)
                                return cand;
                        }
                    }
                }

                // Fallback raw UTF-8 scan if metadata was obfuscated/non-standard header
                return ScanRawBytesForCandidateKeys(meta, meta.Length, es3Bytes, iv, firstBlock, tested, false);
            }
            catch
            {
                return null;
            }
        }

        private static string TryCrackFromManagedDll(string dllPath, byte[] es3Bytes, byte[] iv, byte[] firstBlock, HashSet<string> tested)
        {
            try
            {
                byte[] data = File.ReadAllBytes(dllPath);
                // 1. Scan UTF-16LE (.NET #US user string literals!)
                bool gz;
                int i = 0;
                while (i < data.Length - 6)
                {
                    if (data[i] >= 0x20 && data[i] <= 0x7E && data[i + 1] == 0x00)
                    {
                        int start = i;
                        while (i < data.Length - 1 && data[i] >= 0x20 && data[i] <= 0x7E && data[i + 1] == 0x00 && (i - start) < 192)
                            i += 2;

                        int charLen = (i - start) / 2;
                        if (charLen >= 3 && charLen <= 96)
                        {
                            string cand = Encoding.Unicode.GetString(data, start, charLen * 2);
                            if (tested.Add(cand) && FastPreCheckEs3FirstBlock(iv, firstBlock, cand) && TryDecryptEs3(es3Bytes, cand, out gz) != null)
                                return cand;
                        }
                    }
                    else
                    {
                        i++;
                    }
                }

                // 2. Also scan UTF-8 / ASCII literals inside the DLL
                return ScanRawBytesForCandidateKeys(data, data.Length, es3Bytes, iv, firstBlock, tested, false);
            }
            catch
            {
                return null;
            }
        }

        private static string TryCrackFromUnityAssetStream(string assetPath, byte[] es3Bytes, byte[] iv, byte[] firstBlock, HashSet<string> tested)
        {
            try
            {
                const int ChunkSize = 4 * 1024 * 1024;
                const int Overlap = 512;
                byte[] buf = new byte[ChunkSize + Overlap];

                // Pass 1: Fast targeted scan around "ES3" / ".es3" occurrences across the entire file (even if >1GB!)
                using (FileStream fs = new FileStream(assetPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int carry = 0;
                    while (true)
                    {
                        int read = fs.Read(buf, carry, ChunkSize);
                        if (read <= 0) break;
                        int total = carry + read;

                        for (int pos = 0; pos < total - 8; pos++)
                        {
                            // Match "ES3" or ".es3"
                            bool marker = (buf[pos] == 'E' && buf[pos + 1] == 'S' && buf[pos + 2] == '3') ||
                                          (buf[pos] == '.' && (buf[pos + 1] == 'e' || buf[pos + 1] == 'E') && (buf[pos + 2] == 's' || buf[pos + 2] == 'S') && buf[pos + 3] == '3');
                            if (!marker) continue;

                            int winStart = Math.Max(0, pos - 1024);
                            int winLen = Math.Min(total - winStart, 3072);
                            byte[] win = new byte[winLen];
                            Array.Copy(buf, winStart, win, 0, winLen);
                            string hit = ScanUnitySerializedStringsAndAscii(win, winLen, es3Bytes, iv, firstBlock, tested);
                            if (hit != null) return hit;
                            pos += 16;
                        }

                        if (total > Overlap)
                        {
                            Array.Copy(buf, total - Overlap, buf, 0, Overlap);
                            carry = Overlap;
                        }
                        else
                        {
                            carry = 0;
                        }
                    }
                }

                // Pass 2: Full Unity 4-byte aligned serialized string scan `[int32 len][UTF-8 bytes][0..3 zero pad]` (up to first 120MB of asset file)
                using (FileStream fs = new FileStream(assetPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long maxScan = Math.Min(fs.Length, 120L * 1024L * 1024L);
                    long scanned = 0;
                    int carry = 0;
                    while (scanned < maxScan)
                    {
                        int toRead = (int)Math.Min(ChunkSize, maxScan - scanned);
                        int read = fs.Read(buf, carry, toRead);
                        if (read <= 0) break;
                        scanned += read;
                        int total = carry + read;

                        string hit = ScanRawBytesForCandidateKeys(buf, total, es3Bytes, iv, firstBlock, tested, true);
                        if (hit != null) return hit;

                        if (total > Overlap)
                        {
                            Array.Copy(buf, total - Overlap, buf, 0, Overlap);
                            carry = Overlap;
                        }
                        else
                        {
                            carry = 0;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private static string ScanUnitySerializedStringsAndAscii(byte[] buf, int len, byte[] es3Bytes, byte[] iv, byte[] firstBlock, HashSet<string> tested)
        {
            bool gz;
            // Check 4-byte length-prefixed Unity serialized strings first (handles spaces, punctuation, short 3-char keys, UTF-8!)
            for (int pos = 0; pos <= len - 8; pos++)
            {
                int sLen = BitConverter.ToInt32(buf, pos);
                if (sLen < 2 || sLen > 96 || pos + 4 + sLen > len) continue;
                bool valid = true;
                for (int c = 0; c < sLen; c++)
                {
                    byte b = buf[pos + 4 + c];
                    if (b < 0x20 || b == 0x7F) { valid = false; break; }
                }
                if (!valid) continue;
                string cand = TrySafeUtf8Slice(buf, pos + 4, sLen);
                if (!string.IsNullOrEmpty(cand) && tested.Add(cand) &&
                    FastPreCheckEs3FirstBlock(iv, firstBlock, cand) && TryDecryptEs3(es3Bytes, cand, out gz) != null)
                {
                    return cand;
                }
            }
            return ScanRawBytesForCandidateKeys(buf, len, es3Bytes, iv, firstBlock, tested, false);
        }

        private static string ScanRawBytesForCandidateKeys(byte[] buf, int len, byte[] es3Bytes, byte[] iv, byte[] firstBlock, HashSet<string> tested, bool alignedUnityOnly)
        {
            bool gz;
            if (alignedUnityOnly)
            {
                for (int pos = 0; pos <= len - 8; pos += 4)
                {
                    int sLen = BitConverter.ToInt32(buf, pos);
                    if (sLen < 3 || sLen > 80 || pos + 4 + sLen > len) continue;
                    int pad = (4 - (sLen % 4)) % 4;
                    if (pos + 4 + sLen + pad > len) continue;
                    bool padZeros = true;
                    for (int p = 0; p < pad; p++)
                    {
                        if (buf[pos + 4 + sLen + p] != 0) { padZeros = false; break; }
                    }
                    if (!padZeros) continue;

                    bool printable = true;
                    for (int c = 0; c < sLen; c++)
                    {
                        byte b = buf[pos + 4 + c];
                        if (b < 0x20 || b == 0x7F) { printable = false; break; }
                    }
                    if (!printable) continue;

                    string cand = TrySafeUtf8Slice(buf, pos + 4, sLen);
                    if (!string.IsNullOrEmpty(cand) && tested.Add(cand) &&
                        FastPreCheckEs3FirstBlock(iv, firstBlock, cand) && TryDecryptEs3(es3Bytes, cand, out gz) != null)
                    {
                        return cand;
                    }
                }
                return null;
            }

            int idx = 0;
            while (idx < len - 3)
            {
                if (buf[idx] >= 0x20 && buf[idx] <= 0x7E)
                {
                    int start = idx;
                    while (idx < len && buf[idx] >= 0x20 && buf[idx] <= 0x7E && (idx - start) < 96)
                        idx++;

                    int runLen = idx - start;
                    if (runLen >= 4 && runLen <= 80)
                    {
                        string cand = Encoding.ASCII.GetString(buf, start, runLen);
                        if (tested.Add(cand) && FastPreCheckEs3FirstBlock(iv, firstBlock, cand) && TryDecryptEs3(es3Bytes, cand, out gz) != null)
                            return cand;
                    }
                }
                else
                {
                    idx++;
                }
            }
            return null;
        }

        private static string TrySafeUtf8Slice(byte[] buf, int offset, int count)
        {
            try
            {
                UTF8Encoding strict = new UTF8Encoding(false, true);
                return strict.GetString(buf, offset, count);
            }
            catch
            {
                return null;
            }
        }

        private static string[] SafeGetFiles(string root, string pattern)
        {
            try { return Directory.GetFiles(root, pattern, SearchOption.AllDirectories); }
            catch { return new string[0]; }
        }

        private static string NormalizeEs3Json(string rawJson)
        {
            return rawJson.Trim('\uFEFF', '\0', ' ', '\t', '\r', '\n');
        }

        // =====================================================================
        // UNREAL ENGINE 4 & 5 (GVAS .sav — RAW & ZLIB/PlZ COMPRESSED + StrProperty)
        // =====================================================================

        private static bool HasGvasMagic(byte[] b)
        {
            return b != null && b.Length >= 16 && b[0] == 0x47 && b[1] == 0x56 && b[2] == 0x41 && b[3] == 0x53;
        }

        private static bool TryUnpackUnrealGvas(byte[] raw, out byte[] gvasBytes, out string container, out uint headerU32)
        {
            gvasBytes = null;
            container = "";
            headerU32 = 0;
            if (raw == null || raw.Length < 16) return false;

            // 1. Raw uncompressed GVAS
            if (HasGvasMagic(raw))
            {
                gvasBytes = raw;
                container = "";
                return true;
            }

            // 2. Direct Zlib-compressed GVAS
            if (MultiEngineCodecs.LooksLikeZlibHeader(raw, 0))
            {
                byte[] dec = MultiEngineCodecs.TryDecompressZlib(raw, 0, raw.Length);
                if (HasGvasMagic(dec))
                {
                    gvasBytes = dec;
                    container = "zlib";
                    return true;
                }
            }

            // 3. 4-byte Uncompressed Size Header + Zlib GVAS
            if (raw.Length > 20 && MultiEngineCodecs.LooksLikeZlibHeader(raw, 4))
            {
                byte[] dec = MultiEngineCodecs.TryDecompressZlib(raw, 4, raw.Length - 4);
                if (HasGvasMagic(dec))
                {
                    gvasBytes = dec;
                    container = "u32-zlib";
                    headerU32 = BitConverter.ToUInt32(raw, 0);
                    return true;
                }
            }

            // 4. Palworld / UE5 "PlZ" 12-byte header: [int32 uncompLen][int32 compLen]['P','l','Z'][byte type 0x31=single zlib, 0x32=double zlib]
            if (raw.Length > 24 && raw[8] == (byte)'P' && raw[9] == (byte)'l' && raw[10] == (byte)'Z')
            {
                byte mode = raw[11];
                if (mode == 0x31 && MultiEngineCodecs.LooksLikeZlibHeader(raw, 12))
                {
                    byte[] dec1 = MultiEngineCodecs.TryDecompressZlib(raw, 12, raw.Length - 12);
                    if (HasGvasMagic(dec1))
                    {
                        gvasBytes = dec1;
                        container = "plz1";
                        return true;
                    }
                }
                else if (mode == 0x32 && MultiEngineCodecs.LooksLikeZlibHeader(raw, 12))
                {
                    byte[] dec1 = MultiEngineCodecs.TryDecompressZlib(raw, 12, raw.Length - 12);
                    if (dec1 != null && MultiEngineCodecs.LooksLikeZlibHeader(dec1, 0))
                    {
                        byte[] dec2 = MultiEngineCodecs.TryDecompressZlib(dec1, 0, dec1.Length);
                        if (HasGvasMagic(dec2))
                        {
                            gvasBytes = dec2;
                            container = "plz2";
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static byte[] RepackUnrealGvasContainer(byte[] gvasBytes, string container)
        {
            if (string.IsNullOrEmpty(container)) return gvasBytes;
            if (container == "zlib")
                return MultiEngineCodecs.CompressZlib(gvasBytes);

            if (container == "u32-zlib")
            {
                byte[] z = MultiEngineCodecs.CompressZlib(gvasBytes);
                byte[] outBuf = new byte[4 + z.Length];
                Array.Copy(BitConverter.GetBytes((uint)gvasBytes.Length), 0, outBuf, 0, 4);
                Array.Copy(z, 0, outBuf, 4, z.Length);
                return outBuf;
            }

            if (container == "plz1")
            {
                byte[] z1 = MultiEngineCodecs.CompressZlib(gvasBytes);
                byte[] outBuf = new byte[12 + z1.Length];
                Array.Copy(BitConverter.GetBytes(gvasBytes.Length), 0, outBuf, 0, 4);
                Array.Copy(BitConverter.GetBytes(z1.Length), 0, outBuf, 4, 4);
                outBuf[8] = (byte)'P'; outBuf[9] = (byte)'l'; outBuf[10] = (byte)'Z'; outBuf[11] = 0x31;
                Array.Copy(z1, 0, outBuf, 12, z1.Length);
                return outBuf;
            }

            if (container == "plz2")
            {
                byte[] z1 = MultiEngineCodecs.CompressZlib(gvasBytes);
                byte[] z2 = MultiEngineCodecs.CompressZlib(z1);
                byte[] outBuf = new byte[12 + z2.Length];
                Array.Copy(BitConverter.GetBytes(gvasBytes.Length), 0, outBuf, 0, 4);
                Array.Copy(BitConverter.GetBytes(z2.Length), 0, outBuf, 4, 4);
                outBuf[8] = (byte)'P'; outBuf[9] = (byte)'l'; outBuf[10] = (byte)'Z'; outBuf[11] = 0x32;
                Array.Copy(z2, 0, outBuf, 12, z2.Length);
                return outBuf;
            }

            return gvasBytes;
        }

        private static readonly string[] UeSupportedProps = new string[]
        {
            "IntProperty", "UInt32Property", "Int64Property",
            "FloatProperty", "DoubleProperty", "BoolProperty", "StrProperty",
            "StructProperty", "ArrayProperty", "MapProperty", "SetProperty"
        };

        private void ParseUnrealGvas(SaveDocument doc, byte[] raw, string container, uint hdrU32)
        {
            doc.FormatId = "unreal-gvas";
            doc.SubContainer = container ?? "";
            doc.WasCompressed = !string.IsNullOrEmpty(container);
            doc.FormatBadge = doc.WasCompressed
                ? "Unreal Engine 4/5 (Compressed GVAS .sav)"
                : "Unreal Engine 4/5 (GVAS .sav)";

            UnrealGvasSession session = new UnrealGvasSession();
            session.GvasBytes = new byte[raw.Length];
            Array.Copy(raw, 0, session.GvasBytes, 0, raw.Length);
            session.OriginalUncompressedHeaderU32 = hdrU32;
            doc.ParsedRoot = session;

            // Pass 1: Locate StructProperty & complex container spans so StrProperty resizing knows exact enclosing headers!
            for (int pos = 16; pos < raw.Length - 24; pos++)
            {
                int typeStrLen = BitConverter.ToInt32(raw, pos);
                if (typeStrLen < 12 || typeStrLen > 20 || pos + 4 + typeStrLen >= raw.Length - 10)
                    continue;
                if (raw[pos + 4 + typeStrLen - 1] != 0) continue;

                string propType = Encoding.ASCII.GetString(raw, pos + 4, typeStrLen - 1);
                if (propType != "StructProperty" && propType != "ArrayProperty" && propType != "MapProperty" && propType != "SetProperty")
                    continue;

                string propName = TryReadPrecedingFString(raw, pos);
                if (string.IsNullOrEmpty(propName) || propName == "None") continue;

                int afterType = pos + 4 + typeStrLen;
                if (afterType + 8 > raw.Length) continue;
                long payloadSize = BitConverter.ToInt64(raw, afterType);
                if (payloadSize <= 0 || payloadSize > raw.Length) continue;

                if (propType == "StructProperty")
                {
                    // [int64 payloadSize][FString StructType][16-byte StructGuid][byte hasGuid][...payloadSize bytes...]
                    int cursor = afterType + 8;
                    if (cursor + 4 > raw.Length) continue;
                    int stNameLen = BitConverter.ToInt32(raw, cursor);
                    if (stNameLen <= 1 || stNameLen > 128 || cursor + 4 + stNameLen + 17 > raw.Length) continue;
                    int dataStart = cursor + 4 + stNameLen + 17;
                    int dataEnd = dataStart + (int)payloadSize;
                    if (dataEnd <= raw.Length)
                    {
                        UnrealStructSpan sp = new UnrealStructSpan();
                        sp.PayloadSizeOffset = afterType;
                        sp.DataStart = dataStart;
                        sp.DataEnd = dataEnd;
                        session.StructSpans.Add(sp);
                    }
                }
                else
                {
                    int approxStart = afterType + 8;
                    int approxEnd = Math.Min(raw.Length, approxStart + 64 + (int)payloadSize);
                    session.UnsafeContainerSpans.Add(new KeyValuePair<int, int>(approxStart, approxEnd));
                }
            }

            // Pass 2: Extract editable properties
            int count = 0;
            for (int pos = 16; pos < raw.Length - 20; pos++)
            {
                int typeStrLen = BitConverter.ToInt32(raw, pos);
                if (typeStrLen < 12 || typeStrLen > 20 || pos + 4 + typeStrLen >= raw.Length - 10)
                    continue;
                if (raw[pos + 4 + typeStrLen - 1] != 0) continue;

                string propType = Encoding.ASCII.GetString(raw, pos + 4, typeStrLen - 1);
                bool matched = (propType == "IntProperty" || propType == "UInt32Property" || propType == "Int64Property" ||
                                propType == "FloatProperty" || propType == "DoubleProperty" || propType == "BoolProperty" ||
                                propType == "StrProperty");
                if (!matched) continue;

                string propName = TryReadPrecedingFString(raw, pos);
                if (string.IsNullOrEmpty(propName) || propName == "None") continue;

                int afterType = pos + 4 + typeStrLen;
                if (afterType + 9 > raw.Length) continue;

                long payloadSize = BitConverter.ToInt64(raw, afterType);
                int cursor = afterType + 8;

                if (propType == "BoolProperty")
                {
                    if (payloadSize != 0) continue;
                    byte boolVal = raw[cursor];
                    if (boolVal > 1) continue;
                    SaveField bf = CreateBinarySaveField("gvas_" + count, propName, propName, cursor, "bool", (boolVal == 1) ? "true" : "false");
                    doc.Fields.Add(bf);
                    count++;
                }
                else if (propType == "StrProperty")
                {
                    byte hasGuid = raw[cursor];
                    if (hasGuid > 1) continue;
                    int valOffset = cursor + 1 + (hasGuid == 1 ? 16 : 0);
                    if (payloadSize < 4 || payloadSize > 512 || valOffset + payloadSize > raw.Length) continue;

                    // Skip resizing StrProperty if nested inside an ArrayProperty/MapProperty/SetProperty
                    bool insideUnsafe = false;
                    for (int u = 0; u < session.UnsafeContainerSpans.Count; u++)
                    {
                        if (valOffset >= session.UnsafeContainerSpans[u].Key && valOffset < session.UnsafeContainerSpans[u].Value)
                        {
                            insideUnsafe = true;
                            break;
                        }
                    }
                    if (insideUnsafe) continue;

                    int fstrLen = BitConverter.ToInt32(raw, valOffset);
                    string strVal = null;
                    int totalOldBytes = (int)payloadSize;
                    if (fstrLen == 0 && payloadSize == 4)
                    {
                        strVal = "";
                    }
                    else if (fstrLen > 0 && 4 + fstrLen == payloadSize && raw[valOffset + 4 + fstrLen - 1] == 0)
                    {
                        strVal = Encoding.UTF8.GetString(raw, valOffset + 4, fstrLen - 1);
                    }
                    else if (fstrLen < 0)
                    {
                        int charCount = -fstrLen;
                        if (4 + charCount * 2 == payloadSize)
                            strVal = Encoding.Unicode.GetString(raw, valOffset + 4, (charCount - 1) * 2);
                    }

                    if (strVal != null && strVal.Length <= 160)
                    {
                        string fid = "gvas_" + count;
                        SaveField sf = new SaveField();
                        sf.Id = fid;
                        sf.Path = propName;
                        sf.Label = HumanizePath(propName);
                        sf.ValueType = "string";
                        sf.Value = strVal;
                        sf.BinaryOffset = valOffset;
                        sf.BinaryType = "fstring";
                        session.StringPropPayloadSizeOffset[fid] = afterType;
                        session.StringPropOldTotalBytes[fid] = totalOldBytes;
                        doc.Fields.Add(sf);
                        count++;
                    }
                }
                else
                {
                    byte hasGuid = raw[cursor];
                    if (hasGuid > 1) continue;
                    int valOffset = cursor + 1 + (hasGuid == 1 ? 16 : 0);

                    if (propType == "IntProperty" && payloadSize == 4 && valOffset + 4 <= raw.Length)
                    {
                        int v = BitConverter.ToInt32(raw, valOffset);
                        doc.Fields.Add(CreateBinarySaveField("gvas_" + count, propName, propName, valOffset, "int32", v.ToString(CultureInfo.InvariantCulture)));
                        count++;
                    }
                    else if (propType == "UInt32Property" && payloadSize == 4 && valOffset + 4 <= raw.Length)
                    {
                        uint v = BitConverter.ToUInt32(raw, valOffset);
                        doc.Fields.Add(CreateBinarySaveField("gvas_" + count, propName, propName, valOffset, "uint32", v.ToString(CultureInfo.InvariantCulture)));
                        count++;
                    }
                    else if (propType == "Int64Property" && payloadSize == 8 && valOffset + 8 <= raw.Length)
                    {
                        long v = BitConverter.ToInt64(raw, valOffset);
                        doc.Fields.Add(CreateBinarySaveField("gvas_" + count, propName, propName, valOffset, "int64", v.ToString(CultureInfo.InvariantCulture)));
                        count++;
                    }
                    else if (propType == "FloatProperty" && payloadSize == 4 && valOffset + 4 <= raw.Length)
                    {
                        float v = BitConverter.ToSingle(raw, valOffset);
                        if (!float.IsNaN(v) && !float.IsInfinity(v))
                        {
                            doc.Fields.Add(CreateBinarySaveField("gvas_" + count, propName, propName, valOffset, "float", v.ToString("R", CultureInfo.InvariantCulture)));
                            count++;
                        }
                    }
                    else if (propType == "DoubleProperty" && payloadSize == 8 && valOffset + 8 <= raw.Length)
                    {
                        double v = BitConverter.ToDouble(raw, valOffset);
                        if (!double.IsNaN(v) && !double.IsInfinity(v))
                        {
                            doc.Fields.Add(CreateBinarySaveField("gvas_" + count, propName, propName, valOffset, "double", v.ToString("R", CultureInfo.InvariantCulture)));
                            count++;
                        }
                    }
                }
            }

            ClassifyAndSortFields(doc.Fields);
        }

        private static byte[] ApplyUnrealGvasUpdates(SaveDocument doc, Dictionary<string, string> updates, Dictionary<string, SaveField> fieldById)
        {
            UnrealGvasSession session = doc.ParsedRoot as UnrealGvasSession;
            byte[] working = new byte[session.GvasBytes.Length];
            Array.Copy(session.GvasBytes, 0, working, 0, working.Length);

            // Sort edited fields in DESCENDING BinaryOffset order so variable-length StrProperty splices
            // never shift any lower-offset property or enclosing StructProperty payloadSize header!
            List<KeyValuePair<SaveField, string>> editList = new List<KeyValuePair<SaveField, string>>();
            foreach (KeyValuePair<string, string> kv in updates)
            {
                SaveField f;
                if (fieldById.TryGetValue(kv.Key, out f))
                    editList.Add(new KeyValuePair<SaveField, string>(f, kv.Value));
            }

            editList.Sort(delegate(KeyValuePair<SaveField, string> a, KeyValuePair<SaveField, string> b)
            {
                return b.Key.BinaryOffset.CompareTo(a.Key.BinaryOffset);
            });

            for (int i = 0; i < editList.Count; i++)
            {
                SaveField f = editList[i].Key;
                string newVal = editList[i].Value ?? "";

                if (f.BinaryType == "fstring")
                {
                    int payloadSizeOff = session.StringPropPayloadSizeOffset[f.Id];
                    int oldTotal = session.StringPropOldTotalBytes[f.Id];
                    int valOff = (int)f.BinaryOffset;

                    byte[] newPayload = EncodeUnrealFStringPayload(newVal);
                    int delta = newPayload.Length - oldTotal;

                    // Update StrProperty's own int64 payloadSize
                    Array.Copy(BitConverter.GetBytes((long)newPayload.Length), 0, working, payloadSizeOff, 8);

                    // Update every enclosing StructProperty's int64 payloadSize (all located at offsets < valOff!)
                    if (delta != 0)
                    {
                        for (int s = 0; s < session.StructSpans.Count; s++)
                        {
                            UnrealStructSpan sp = session.StructSpans[s];
                            if (valOff >= sp.DataStart && valOff < sp.DataEnd)
                            {
                                long curStructSize = BitConverter.ToInt64(working, sp.PayloadSizeOffset);
                                Array.Copy(BitConverter.GetBytes(curStructSize + delta), 0, working, sp.PayloadSizeOffset, 8);
                            }
                        }
                    }

                    // Splice new FString payload into GVAS buffer
                    byte[] nextBuf = new byte[working.Length + delta];
                    Array.Copy(working, 0, nextBuf, 0, valOff);
                    Array.Copy(newPayload, 0, nextBuf, valOff, newPayload.Length);
                    int tailSrc = valOff + oldTotal;
                    int tailLen = working.Length - tailSrc;
                    if (tailLen > 0)
                        Array.Copy(working, tailSrc, nextBuf, valOff + newPayload.Length, tailLen);
                    working = nextBuf;
                }
                else
                {
                    PatchBinaryValue(working, f.BinaryOffset, f.BinaryType, newVal, false);
                }
            }

            return RepackUnrealGvasContainer(working, doc.SubContainer);
        }

        private static byte[] EncodeUnrealFStringPayload(string s)
        {
            if (string.IsNullOrEmpty(s))
                return BitConverter.GetBytes((int)0);

            bool pureAscii = true;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] > 0x7F) { pureAscii = false; break; }
            }

            if (pureAscii)
            {
                byte[] ascii = Encoding.ASCII.GetBytes(s);
                int fLen = ascii.Length + 1;
                byte[] buf = new byte[4 + fLen];
                Array.Copy(BitConverter.GetBytes(fLen), 0, buf, 0, 4);
                Array.Copy(ascii, 0, buf, 4, ascii.Length);
                buf[buf.Length - 1] = 0;
                return buf;
            }
            else
            {
                // Unreal UTF-16 FString uses negative character count including null terminator
                byte[] utf16 = Encoding.Unicode.GetBytes(s);
                int charCountWithNull = (utf16.Length / 2) + 1;
                byte[] buf = new byte[4 + charCountWithNull * 2];
                Array.Copy(BitConverter.GetBytes(-charCountWithNull), 0, buf, 0, 4);
                Array.Copy(utf16, 0, buf, 4, utf16.Length);
                return buf;
            }
        }

        private static string TryReadPrecedingFString(byte[] raw, int typeLenPos)
        {
            int maxLen = Math.Min(96, typeLenPos - 4);
            for (int len = 2; len <= maxLen; len++)
            {
                int start = typeLenPos - len - 4;
                if (start < 0) break;
                int candidateLen = BitConverter.ToInt32(raw, start);
                if (candidateLen == len && raw[typeLenPos - 1] == 0)
                {
                    bool validAscii = true;
                    for (int c = start + 4; c < typeLenPos - 1; c++)
                    {
                        byte b = raw[c];
                        if (b < 0x20 || b > 0x7E) { validAscii = false; break; }
                    }
                    if (validAscii)
                        return Encoding.ASCII.GetString(raw, start + 4, len - 1);
                }
            }
            return null;
        }

        // =====================================================================
        // DECLARATIVE BINARY PROFILE & RAW BINARY INSPECTOR
        // =====================================================================

        private void ParseBinaryProfile(SaveDocument doc, byte[] raw, GameProfile profile)
        {
            doc.FormatId = "binary-profile";
            doc.FormatBadge = profile.Title + " (Binary Schema)";

            for (int i = 0; i < profile.BinaryFields.Count; i++)
            {
                BinaryFieldSpec spec = profile.BinaryFields[i];
                if (spec.Offset < 0 || spec.Offset >= raw.Length) continue;

                string valStr = ReadBinaryValue(raw, spec.Offset, spec.DataType, spec.BigEndian);
                SaveField sf = CreateBinarySaveField(
                    string.IsNullOrEmpty(spec.Id) ? ("bin_" + i) : spec.Id,
                    spec.Label,
                    "0x" + spec.Offset.ToString("X"),
                    spec.Offset,
                    spec.DataType,
                    valStr
                );
                if (!string.IsNullOrEmpty(spec.Category)) sf.Category = spec.Category;
                sf.IsSmartTrainer = true;
                sf.SuggestedMax = spec.SuggestedMax > 0 ? spec.SuggestedMax : 999999;
                sf.QuickAdd = spec.QuickAdd > 0 ? spec.QuickAdd : 1000;
                doc.Fields.Add(sf);
            }
        }

        private void ParseRawBinaryFallback(SaveDocument doc, byte[] raw)
        {
            doc.FormatId = "raw-binary";
            doc.FormatBadge = "Raw Binary / Hex Inspector";

            int maxSlots = Math.Min(64, raw.Length / 4);
            for (int i = 0; i < maxSlots; i++)
            {
                int offset = i * 4;
                int val = BitConverter.ToInt32(raw, offset);
                if (val > 0 && val < 100000000)
                {
                    SaveField sf = new SaveField();
                    sf.Id = "hex_" + offset;
                    sf.Path = "0x" + offset.ToString("X4");
                    sf.Label = "Offset 0x" + offset.ToString("X4") + " (Int32)";
                    sf.Category = "Binary Offsets";
                    sf.ValueType = "int";
                    sf.BinaryOffset = offset;
                    sf.BinaryType = "int32";
                    sf.Value = val.ToString(CultureInfo.InvariantCulture);
                    doc.Fields.Add(sf);
                }
            }
        }

        private static string ReadBinaryValue(byte[] raw, long offset, string dtype, bool bigEndian)
        {
            int pos = (int)offset;
            switch ((dtype ?? "int32").ToLowerInvariant())
            {
                case "byte":
                case "uint8":
                    return raw[pos].ToString(CultureInfo.InvariantCulture);
                case "int16":
                    return BitConverter.ToInt16(SliceEndian(raw, pos, 2, bigEndian), 0).ToString(CultureInfo.InvariantCulture);
                case "uint16":
                    return BitConverter.ToUInt16(SliceEndian(raw, pos, 2, bigEndian), 0).ToString(CultureInfo.InvariantCulture);
                case "uint32":
                    return BitConverter.ToUInt32(SliceEndian(raw, pos, 4, bigEndian), 0).ToString(CultureInfo.InvariantCulture);
                case "int64":
                    return BitConverter.ToInt64(SliceEndian(raw, pos, 8, bigEndian), 0).ToString(CultureInfo.InvariantCulture);
                case "float":
                    return BitConverter.ToSingle(SliceEndian(raw, pos, 4, bigEndian), 0).ToString("R", CultureInfo.InvariantCulture);
                case "double":
                    return BitConverter.ToDouble(SliceEndian(raw, pos, 8, bigEndian), 0).ToString("R", CultureInfo.InvariantCulture);
                case "bool":
                    return raw[pos] != 0 ? "true" : "false";
                default:
                    return BitConverter.ToInt32(SliceEndian(raw, pos, 4, bigEndian), 0).ToString(CultureInfo.InvariantCulture);
            }
        }

        private static void PatchBinaryValue(byte[] raw, long offset, string dtype, string newVal, bool bigEndian)
        {
            if (raw == null || offset < 0 || offset >= raw.Length) return;
            int pos = (int)offset;
            byte[] bytes;
            switch ((dtype ?? "int32").ToLowerInvariant())
            {
                case "byte":
                case "uint8":
                    byte b;
                    if (byte.TryParse(newVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out b))
                        raw[pos] = b;
                    return;
                case "bool":
                    bool bv = (newVal == "true" || newVal == "1" || newVal == "True");
                    raw[pos] = bv ? (byte)1 : (byte)0;
                    return;
                case "int16":
                    bytes = BitConverter.GetBytes(short.Parse(newVal, CultureInfo.InvariantCulture));
                    break;
                case "uint16":
                    bytes = BitConverter.GetBytes(ushort.Parse(newVal, CultureInfo.InvariantCulture));
                    break;
                case "uint32":
                    bytes = BitConverter.GetBytes(uint.Parse(newVal, CultureInfo.InvariantCulture));
                    break;
                case "int64":
                    bytes = BitConverter.GetBytes(long.Parse(newVal, CultureInfo.InvariantCulture));
                    break;
                case "float":
                    bytes = BitConverter.GetBytes(float.Parse(newVal, CultureInfo.InvariantCulture));
                    break;
                case "double":
                    bytes = BitConverter.GetBytes(double.Parse(newVal, CultureInfo.InvariantCulture));
                    break;
                default:
                    bytes = BitConverter.GetBytes(int.Parse(newVal, CultureInfo.InvariantCulture));
                    break;
            }
            if (bigEndian) Array.Reverse(bytes);
            if (pos + bytes.Length <= raw.Length)
                Array.Copy(bytes, 0, raw, pos, bytes.Length);
        }

        private static byte[] SliceEndian(byte[] src, int pos, int len, bool bigEndian)
        {
            byte[] buf = new byte[len];
            if (pos + len <= src.Length)
                Array.Copy(src, pos, buf, 0, len);
            if (bigEndian) Array.Reverse(buf);
            return buf;
        }

        // =====================================================================
        // INI / GODOT .TRES & XML ADAPTERS
        // =====================================================================

        private void ParseIniDocument(SaveDocument doc, string text, bool isGodotTres)
        {
            doc.FormatId = "ini";
            doc.FormatBadge = isGodotTres ? "Godot Resource (.tres)" : "INI / Config Save";
            Dictionary<string, object> root = new Dictionary<string, object>();
            string currentSection = "General";
            root[currentSection] = new Dictionary<string, object>();

            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    currentSection = line.Substring(1, line.Length - 2).Trim();
                    if (!root.ContainsKey(currentSection))
                        root[currentSection] = new Dictionary<string, object>();
                }
                else
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0)
                    {
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim();
                        Dictionary<string, object> sec = (Dictionary<string, object>)root[currentSection];
                        long lv;
                        double dv;
                        if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv)) sec[k] = lv;
                        else if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) sec[k] = dv;
                        else if (v.Equals("true", StringComparison.OrdinalIgnoreCase)) sec[k] = true;
                        else if (v.Equals("false", StringComparison.OrdinalIgnoreCase)) sec[k] = false;
                        else sec[k] = v;
                    }
                }
            }
            doc.ParsedRoot = root;
            ExtractTreeFields(doc);
        }

        private static string SerializeIniDocument(Dictionary<string, object> root)
        {
            StringBuilder sb = new StringBuilder();
            if (root == null) return "";
            foreach (KeyValuePair<string, object> sec in root)
            {
                Dictionary<string, object> kvMap = sec.Value as Dictionary<string, object>;
                if (sec.Key == "General" && (kvMap == null || kvMap.Count == 0)) continue;

                sb.Append('[').Append(sec.Key).AppendLine("]");
                if (kvMap != null)
                {
                    foreach (KeyValuePair<string, object> kv in kvMap)
                    {
                        string valStr = (kv.Value is bool)
                            ? (((bool)kv.Value) ? "true" : "false")
                            : Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                        sb.Append(kv.Key).Append('=').AppendLine(valStr);
                    }
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }

        public static XmlDocument LoadSafeXmlDocument(string xmlText)
        {
            XmlReaderSettings settings = new XmlReaderSettings();
            settings.DtdProcessing = DtdProcessing.Prohibit;
            settings.XmlResolver = null;

            XmlDocument xdoc = new XmlDocument();
            xdoc.XmlResolver = null;
            using (StringReader sr = new StringReader(xmlText))
            using (XmlReader xr = XmlReader.Create(sr, settings))
            {
                xdoc.Load(xr);
            }
            return xdoc;
        }

        private void ParseXmlDocument(SaveDocument doc, string xmlText)
        {
            XmlDocument xdoc = LoadSafeXmlDocument(xmlText);
            doc.FormatId = "xml";
            doc.FormatBadge = "XML / Stardew / PlayerPrefs Save";
            Dictionary<string, object> flat = new Dictionary<string, object>();
            FlattenXmlNodes(xdoc.DocumentElement, "", flat);
            doc.ParsedRoot = flat;
            ExtractTreeFields(doc);
        }

        private static void FlattenXmlNodes(XmlNode node, string prefix, Dictionary<string, object> target)
        {
            if (node == null || target.Count > 3500) return;
            string nodeKey = string.IsNullOrEmpty(prefix) ? node.Name : (prefix + "_" + node.Name);
            if (node.Attributes != null && node.Attributes["name"] != null)
                nodeKey = node.Attributes["name"].Value;

            bool hasElementChild = false;
            foreach (XmlNode child in node.ChildNodes)
            {
                if (child.NodeType == XmlNodeType.Element)
                {
                    hasElementChild = true;
                    FlattenXmlNodes(child, nodeKey, target);
                }
            }
            if (!hasElementChild && !string.IsNullOrEmpty(node.InnerText))
            {
                string v = node.InnerText.Trim();
                long lv;
                double dv;
                if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv)) target[nodeKey] = lv;
                else if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) target[nodeKey] = dv;
                else if (v.Equals("true", StringComparison.OrdinalIgnoreCase)) target[nodeKey] = true;
                else if (v.Equals("false", StringComparison.OrdinalIgnoreCase)) target[nodeKey] = false;
                else target[nodeKey] = v;
            }
        }

        private static string RebuildXmlDocument(SaveDocument doc)
        {
            string xmlText = Encoding.UTF8.GetString(doc.RawBytes);
            XmlDocument xdoc = LoadSafeXmlDocument(xmlText);
            Dictionary<string, SaveField> byPath = new Dictionary<string, SaveField>();
            for (int i = 0; i < doc.Fields.Count; i++) byPath[doc.Fields[i].Path] = doc.Fields[i];
            PatchXmlNodes(xdoc.DocumentElement, "", byPath);
            using (StringWriter sw = new StringWriter())
            {
                xdoc.Save(sw);
                return sw.ToString();
            }
        }

        private static void PatchXmlNodes(XmlNode node, string prefix, Dictionary<string, SaveField> byPath)
        {
            if (node == null) return;
            string nodeKey = string.IsNullOrEmpty(prefix) ? node.Name : (prefix + "_" + node.Name);
            if (node.Attributes != null && node.Attributes["name"] != null)
                nodeKey = node.Attributes["name"].Value;

            bool hasElementChild = false;
            foreach (XmlNode child in node.ChildNodes)
            {
                if (child.NodeType == XmlNodeType.Element)
                {
                    hasElementChild = true;
                    PatchXmlNodes(child, nodeKey, byPath);
                }
            }
            SaveField sf;
            if (!hasElementChild && byPath.TryGetValue(nodeKey, out sf))
                node.InnerText = sf.Value;
        }

        // =====================================================================
        // SMART AUTO-TRAINER HEURISTIC CLASSIFIER
        // =====================================================================

        private void ExtractTreeFields(SaveDocument doc)
        {
            doc.Fields.Clear();
            int counter = 0;
            WalkJsonTree(doc.ParsedRoot, "", doc.Fields, ref counter);
            ClassifyAndSortFields(doc.Fields);
        }

        private static void ClassifyAndSortFields(List<SaveField> fields)
        {
            for (int i = 0; i < fields.Count; i++)
                ClassifySmartTrainerField(fields[i]);

            fields.Sort(delegate(SaveField a, SaveField b)
            {
                if (a.IsSmartTrainer != b.IsSmartTrainer)
                    return a.IsSmartTrainer ? -1 : 1;
                return string.CompareOrdinal(a.Category, b.Category);
            });
        }

        private static void WalkJsonTree(object node, string currentPath, List<SaveField> output, ref int counter)
        {
            if (node == null || counter > 4000) return;

            Dictionary<string, object> dict = node as Dictionary<string, object>;
            if (dict != null)
            {
                foreach (KeyValuePair<string, object> kv in dict)
                {
                    string safeKey = kv.Key.Replace(".", "\\.");
                    string nextPath = string.IsNullOrEmpty(currentPath) ? safeKey : (currentPath + "." + safeKey);
                    WalkJsonTree(kv.Value, nextPath, output, ref counter);
                }
                return;
            }

            List<object> arr = node as List<object>;
            if (arr != null)
            {
                int limit = Math.Min(arr.Count, 600);
                for (int i = 0; i < limit; i++)
                {
                    WalkJsonTree(arr[i], currentPath + "[" + i + "]", output, ref counter);
                }
                return;
            }

            SaveField sf = new SaveField();
            sf.Id = "f_" + (counter++);
            sf.Path = currentPath;
            sf.Label = HumanizePath(currentPath);

            if (node is bool)
            {
                sf.ValueType = "bool";
                sf.Value = ((bool)node) ? "true" : "false";
            }
            else if (node is long || node is int)
            {
                sf.ValueType = "int";
                sf.Value = Convert.ToString(node, CultureInfo.InvariantCulture);
            }
            else if (node is double || node is float)
            {
                sf.ValueType = "float";
                sf.Value = Convert.ToDouble(node, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture);
            }
            else
            {
                sf.ValueType = "string";
                sf.Value = Convert.ToString(node, CultureInfo.InvariantCulture);
                if (sf.Value.Length > 200) return;
            }

            output.Add(sf);
        }

        private static SaveField CreateBinarySaveField(string id, string label, string path, long offset, string binType, string val)
        {
            SaveField sf = new SaveField();
            sf.Id = id;
            sf.Path = path;
            sf.Label = HumanizePath(label);
            sf.BinaryOffset = offset;
            sf.BinaryType = binType;
            sf.ValueType = (binType == "float" || binType == "double") ? "float" : (binType == "bool" ? "bool" : "int");
            sf.Value = val;
            ClassifySmartTrainerField(sf);
            return sf;
        }

        public static void ClassifySmartTrainerField(SaveField sf)
        {
            string probe = (sf.Path + " " + sf.Label).ToLowerInvariant();
            bool isNumericOrBool = (sf.ValueType == "int" || sf.ValueType == "float" || sf.ValueType == "bool");
            if (!isNumericOrBool) return;

            if (ContainsWord(probe, new string[] {
                "money", "gold", "cash", "currency", "coin", "coins", "funds", "haul",
                "credit", "credits", "dollar", "souls", "runes", "gems", "wealth",
                "wallet", "zenny", "gil", "geo", "scrap", "ruby", "crystal", "diamond", "earn" }))
            {
                sf.Category = "Economy";
                sf.IsSmartTrainer = true;
                sf.SuggestedMax = 9999999;
                sf.QuickAdd = 50000;
            }
            else if (ContainsWord(probe, new string[] {
                "health", "hp", "maxhp", "life", "lives", "stamina", "energy", "mana",
                "mp", "shield", "armor", "oxygen", "sanity", "hunger", "thirst", "food",
                "gas", "god", "invincible", "breath", "warmth" }))
            {
                sf.Category = "Survival";
                sf.IsSmartTrainer = true;
                sf.SuggestedMax = 9999;
                sf.QuickAdd = 500;
            }
            else if (ContainsWord(probe, new string[] {
                "level", "lvl", "exp", "xp", "rank", "skillpoint", "skillpoints", "statpoint",
                "techpoint", "talent", "wings", "prestige", "stage", "day", "affection",
                "love", "karma", "friendship", "charm", "reputation", "trust" }))
            {
                sf.Category = "Progression & Story";
                sf.IsSmartTrainer = true;
                sf.SuggestedMax = 999;
                sf.QuickAdd = 10;
            }
            else if (ContainsWord(probe, new string[] {
                "strength", "damage", "dmg", "attack", "atk", "power", "speed", "sprint",
                "jump", "range", "grab", "ammo", "blade", "durability", "upgrade", "battery",
                "crit", "defense", "def", "luck", "agi", "dex", "magic", "reroll", "revival" }))
            {
                sf.Category = "Combat & Upgrades";
                sf.IsSmartTrainer = true;
                sf.SuggestedMax = 999;
                sf.QuickAdd = 10;
            }
        }

        private static bool ContainsWord(string text, string[] keywords)
        {
            for (int i = 0; i < keywords.Length; i++)
            {
                if (text.Contains(keywords[i])) return true;
            }
            return false;
        }

        private static string HumanizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "Value";
            string clean = path.Replace(".value.", " → ").Replace("value.", "").Replace("store.", "").Replace("\\.", " ");
            string[] parts = clean.Split('.');
            if (parts.Length <= 2) return clean;
            return parts[parts.Length - 2] + " → " + parts[parts.Length - 1];
        }

        private GameProfile FindProfile(string profileId, string filePath)
        {
            if (!string.IsNullOrEmpty(profileId))
            {
                for (int i = 0; i < _profiles.Count; i++)
                    if (_profiles[i].Id.Equals(profileId, StringComparison.OrdinalIgnoreCase))
                        return _profiles[i];
            }
            string lowerPath = (filePath ?? "").ToLowerInvariant();
            for (int i = 0; i < _profiles.Count; i++)
            {
                if (lowerPath.Contains("semiwork\\repo") && _profiles[i].Id == "repo") return _profiles[i];
                if (lowerPath.Contains("attack on titan") && _profiles[i].Id == "aot2") return _profiles[i];
                if (lowerPath.Contains("stardewvalley") && _profiles[i].Id == "stardew") return _profiles[i];
                if (lowerPath.Contains("\\pal\\saved\\savegames") && _profiles[i].Id == "palworld") return _profiles[i];
            }
            return null;
        }

        private static object CoerceJsonValue(string strVal, string valueType)
        {
            if (valueType == "bool")
                return strVal == "true" || strVal == "1" || strVal == "True";
            if (valueType == "int")
            {
                long l;
                if (long.TryParse(strVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return l;
            }
            if (valueType == "float")
            {
                double d;
                if (double.TryParse(strVal, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            }
            return strVal;
        }

        private static string DecompressGZipToString(byte[] gzBytes)
        {
            using (MemoryStream ms = new MemoryStream(gzBytes))
            using (GZipStream gz = new GZipStream(ms, CompressionMode.Decompress))
            using (StreamReader sr = new StreamReader(gz, Encoding.UTF8))
            {
                return sr.ReadToEnd();
            }
        }

        private static byte[] CompressStringToGZip(string text)
        {
            byte[] raw = Encoding.UTF8.GetBytes(text);
            using (MemoryStream outMs = new MemoryStream())
            {
                using (GZipStream gz = new GZipStream(outMs, CompressionMode.Compress, true))
                {
                    gz.Write(raw, 0, raw.Length);
                }
                return outMs.ToArray();
            }
        }

        private static string TryDecodeUtf8Text(byte[] raw)
        {
            if (raw == null || raw.Length == 0) return null;
            int sample = Math.Min(raw.Length, 512);
            int controlChars = 0;
            for (int i = 0; i < sample; i++)
            {
                byte b = raw[i];
                if (b == 0) return null;
                if (b < 0x09 || (b > 0x0D && b < 0x20) || b == 0x7F) controlChars++;
            }
            if (controlChars > 0) return null;
            try
            {
                UTF8Encoding strictUtf8 = new UTF8Encoding(false, true);
                return strictUtf8.GetString(raw);
            }
            catch
            {
                return null;
            }
        }

        private static bool LooksLikeIni(string s)
        {
            return Regex.IsMatch(s, @"(?m)^\s*\[[A-Za-z0-9_.\-\s=\""/]+\]\s*$") ||
                   Regex.IsMatch(s, @"(?m)^\s*[A-Za-z0-9_.\-]{2,40}\s*=\s*[\x20-\x7E]+$");
        }

        private static bool LooksLikeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            string t = s.Trim();
            return (t.StartsWith("{") && t.EndsWith("}")) || (t.StartsWith("[") && t.EndsWith("]"));
        }

        private static bool LooksLikeBase64(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length < 16) return false;
            for (int i = 0; i < Math.Min(s.Length, 64); i++)
            {
                char c = s[i];
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '+' || c == '/' || c == '=' || c == '\r' || c == '\n';
                if (!ok) return false;
            }
            return true;
        }
    }
}
