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
    /// Multi-Engine Universal Save Parser, Smart Auto-Trainer Classifier, and Lossless Patcher.
    /// Supports:
    ///   1. Unity Easy Save 3 (.es3) — Plain JSON, GZip, &amp; AES-128-CBC (PBKDF2-HMAC-SHA1 100 iter) + Auto Key Vault &amp; Unity Key Scanner
    ///   2. Unreal Engine 4 &amp; 5 (GVAS .sav) — Binary Property Extractor &amp; Surgical In-Place Binary Patcher
    ///   3. RPG Maker MV (.rpgsave via LZ-String Base64) &amp; RPG Maker MZ / JSON (.rmmzsave, .json, .save)
    ///   4. INI / CFG &amp; XML / Unity PlayerPrefs
    ///   5. Declarative Binary / Hex Game Profiles (profiles/*.json) + Raw Smart Integer Inspector
    /// </summary>
    public class UniversalSaveEngine
    {
        private readonly Dictionary<string, SaveDocument> _loadedDocs = new Dictionary<string, SaveDocument>();
        private readonly List<string> _knownEs3Passwords = new List<string>();
        private readonly List<GameProfile> _profiles;

        public UniversalSaveEngine(List<GameProfile> profiles)
        {
            _profiles = profiles ?? new List<GameProfile>();

            // Built-in Known Unity Easy Save 3 Password Vault (Community open-source documented keys)
            // Includes R.E.P.O. (semiwork) exact ES3 password!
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
        }

        public SaveDocument GetLoadedDocument(string docId)
        {
            SaveDocument doc;
            return _loadedDocs.TryGetValue(docId, out doc) ? doc : null;
        }

        public SaveDocument LoadSaveFile(string filePath, string customPassword, string profileId)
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

            // 1. Check Unreal Engine 4/5 GVAS magic ("GVAS" = 0x47 0x56 0x41 0x53)
            if (raw.Length >= 16 && raw[0] == 0x47 && raw[1] == 0x56 && raw[2] == 0x41 && raw[3] == 0x53)
            {
                ParseUnrealGvas(doc, raw);
                _loadedDocs[doc.DocumentId] = doc;
                return doc;
            }

            // 2. Check if matched profile specifies declarative Binary Offsets
            if (matchedProfile != null && matchedProfile.SaveFormat == "binary-profile" && matchedProfile.BinaryFields.Count > 0)
            {
                ParseBinaryProfile(doc, raw, matchedProfile);
                _loadedDocs[doc.DocumentId] = doc;
                return doc;
            }

            // 3. Check GZip plain JSON / ES3 (0x1F 0x8B)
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
                        _loadedDocs[doc.DocumentId] = doc;
                        return doc;
                    }
                }
                catch { }
            }

            // 4. Check Plain UTF-8 Text formats (JSON, Plain ES3, RPG Maker MV LZ-String, XML, INI)
            string asText = TryDecodeUtf8Text(raw);
            if (asText != null)
            {
                string trimmed = asText.Trim();
                if (LooksLikeJson(trimmed))
                {
                    doc.FormatId = ext == ".es3" ? "unity-es3" : (ext == ".rmmzsave" ? "rpgmaker-mz" : "json");
                    doc.FormatBadge = ext == ".es3" ? "Unity Easy Save 3 (JSON)" :
                                      (ext == ".rmmzsave" ? "RPG Maker MZ (JSON)" : "Universal JSON Save");
                    doc.ParsedRoot = JsonLite.Parse(trimmed);
                    ExtractTreeFields(doc);
                    _loadedDocs[doc.DocumentId] = doc;
                    return doc;
                }

                // RPG Maker MV (.rpgsave) or Base64 LZ-String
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
                            _loadedDocs[doc.DocumentId] = doc;
                            return doc;
                        }
                    }
                    catch { }

                    // Plain Base64 -> JSON (used by many Godot & Unity indie saves)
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
                            _loadedDocs[doc.DocumentId] = doc;
                            return doc;
                        }
                    }
                    catch { }
                }

                // XML / Unity PlayerPrefs
                if (trimmed.StartsWith("<") && trimmed.EndsWith(">"))
                {
                    try
                    {
                        ParseXmlDocument(doc, trimmed);
                        _loadedDocs[doc.DocumentId] = doc;
                        return doc;
                    }
                    catch { }
                }

                // INI / Config (.ini, .cfg, or key=value lines)
                if (ext == ".ini" || ext == ".cfg" || LooksLikeIni(trimmed))
                {
                    ParseIniDocument(doc, asText);
                    _loadedDocs[doc.DocumentId] = doc;
                    return doc;
                }
            }

            // 5. Encrypted Unity Easy Save 3 (.es3 or binary AES-128-CBC with PBKDF2-SHA1 100 iter)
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
                    _loadedDocs[doc.DocumentId] = doc;
                    return doc;
                }
            }

            // 6. Fallback: Universal Raw Binary Smart Inspector (safe 32-bit aligned int preview)
            ParseRawBinaryFallback(doc, raw);
            _loadedDocs[doc.DocumentId] = doc;
            return doc;
        }

        /// <summary>
        /// Applies field edits and writes back to disk in the exact native format (including re-encryption/compression/binary patching).
        /// Always run TimeMachineEngine backup BEFORE calling SaveChanges!
        /// </summary>
        public SaveDocument ApplyEditsAndSave(string docId, Dictionary<string, string> updates, string outputPath)
        {
            SaveDocument doc = GetLoadedDocument(docId);
            if (doc == null) throw new InvalidOperationException("Document session expired or not loaded.");

            string targetPath = string.IsNullOrEmpty(outputPath) ? doc.FilePath : outputPath;

            // Update in-memory field list & underlying structure
            Dictionary<string, SaveField> fieldById = new Dictionary<string, SaveField>();
            for (int i = 0; i < doc.Fields.Count; i++)
                fieldById[doc.Fields[i].Id] = doc.Fields[i];

            foreach (KeyValuePair<string, string> kv in updates)
            {
                SaveField field;
                if (!fieldById.TryGetValue(kv.Key, out field)) continue;
                field.Value = kv.Value;

                if (doc.FormatId == "unreal-gvas" || doc.FormatId == "binary-profile" || doc.FormatId == "raw-binary")
                {
                    PatchBinaryValue(doc.RawBytes, field.BinaryOffset, field.BinaryType, kv.Value, false);
                }
                else if (doc.ParsedRoot != null)
                {
                    object typedVal = CoerceJsonValue(kv.Value, field.ValueType);
                    JsonLite.SetByPath(doc.ParsedRoot, field.Path, typedVal);
                }
            }

            // Serialize back to exact native container format
            if (doc.FormatId == "unreal-gvas" || doc.FormatId == "binary-profile" || doc.FormatId == "raw-binary")
            {
                File.WriteAllBytes(targetPath, doc.RawBytes);
            }
            else if (doc.FormatId == "unity-es3")
            {
                string json = JsonLite.Stringify(doc.ParsedRoot, true);
                if (doc.WasEncrypted)
                {
                    byte[] encrypted = EncryptEs3(json, doc.EncryptionKeyUsed, doc.WasCompressed);
                    File.WriteAllBytes(targetPath, encrypted);
                }
                else if (doc.WasCompressed)
                {
                    File.WriteAllBytes(targetPath, CompressStringToGZip(json));
                }
                else
                {
                    File.WriteAllText(targetPath, json, new UTF8Encoding(false));
                }
            }
            else if (doc.FormatId == "gzip-json")
            {
                string json = JsonLite.Stringify(doc.ParsedRoot, true);
                File.WriteAllBytes(targetPath, CompressStringToGZip(json));
            }
            else if (doc.FormatId == "rpgmaker-mv")
            {
                string json = JsonLite.Stringify(doc.ParsedRoot, false);
                string compressed = LzString.CompressToBase64(json);
                File.WriteAllText(targetPath, compressed, new UTF8Encoding(false));
            }
            else if (doc.FormatId == "base64-json")
            {
                string json = JsonLite.Stringify(doc.ParsedRoot, false);
                string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
                File.WriteAllText(targetPath, b64, new UTF8Encoding(false));
            }
            else if (doc.FormatId == "ini")
            {
                string iniText = SerializeIniDocument(doc.ParsedRoot as Dictionary<string, object>);
                File.WriteAllText(targetPath, iniText, new UTF8Encoding(false));
            }
            else if (doc.FormatId == "xml")
            {
                string xmlText = RebuildXmlDocument(doc);
                File.WriteAllText(targetPath, xmlText, new UTF8Encoding(false));
            }
            else
            {
                string json = JsonLite.Stringify(doc.ParsedRoot, true);
                File.WriteAllText(targetPath, json, new UTF8Encoding(false));
            }

            doc.FileSizeBytes = new FileInfo(targetPath).Length;
            return doc;
        }

        // =====================================================================
        // UNITY EASY SAVE 3 (.es3) AES-128-CBC + PBKDF2-SHA1 (100 iter) ENGINE
        // =====================================================================

        public static string TryDecryptEs3(byte[] fileBytes, string password, out bool wasGzip)
        {
            wasGzip = false;
            if (fileBytes == null || fileBytes.Length <= 16 || string.IsNullOrEmpty(password))
                return null;

            // Ciphertext in CBC mode must be a multiple of 16 bytes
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
        /// Scans a Unity game installation directory (*_Data / Managed / resources.assets) for candidate ES3 encryption passwords
        /// and tests them directly against an encrypted .es3 file!
        /// </summary>
        public string AutoCrackEs3KeyFromGameFolder(string gameFolderPath, string sampleEs3FilePath)
        {
            if (!Directory.Exists(gameFolderPath) || !File.Exists(sampleEs3FilePath))
                return null;

            byte[] es3Bytes = File.ReadAllBytes(sampleEs3FilePath);
            string[] targetFiles = Directory.GetFiles(gameFolderPath, "*.*", SearchOption.AllDirectories);
            Regex asciiCandidate = new Regex(@"[\x20-\x7E]{8,64}", RegexOptions.Compiled);

            for (int f = 0; f < targetFiles.Length; f++)
            {
                string fn = Path.GetFileName(targetFiles[f]).ToLowerInvariant();
                if (fn != "assembly-csharp.dll" && fn != "resources.assets" && fn != "globalgamemanagers.assets" && !fn.Contains("es3"))
                    continue;

                FileInfo fi = new FileInfo(targetFiles[f]);
                if (fi.Length > 35 * 1024 * 1024) continue; // skip huge asset bundles > 35MB for speed

                byte[] data = File.ReadAllBytes(targetFiles[f]);
                string latin = Encoding.GetEncoding("ISO-8859-1").GetString(data);
                MatchCollection matches = asciiCandidate.Matches(latin);
                HashSet<string> tested = new HashSet<string>();
                for (int m = 0; m < matches.Count; m++)
                {
                    string cand = matches[m].Value;
                    if (tested.Contains(cand)) continue;
                    tested.Add(cand);

                    bool gz;
                    if (TryDecryptEs3(es3Bytes, cand, out gz) != null)
                    {
                        if (!_knownEs3Passwords.Contains(cand))
                            _knownEs3Passwords.Insert(0, cand);
                        return cand;
                    }
                }
            }
            return null;
        }

        private static string NormalizeEs3Json(string rawJson)
        {
            // Easy Save 3 occasionally emits unquoted numeric keys in dictionaries; JsonLite handles standard JSON.
            return rawJson.Trim('\uFEFF', '\0', ' ', '\t', '\r', '\n');
        }

        // =====================================================================
        // UNREAL ENGINE 4 & 5 (GVAS .sav) BINARY PROPERTY EXTRACTOR & PATCHER
        // =====================================================================

        private static readonly string[] UeSupportedProps = new string[]
        {
            "IntProperty", "UInt32Property", "Int64Property",
            "FloatProperty", "DoubleProperty", "BoolProperty"
        };

        private void ParseUnrealGvas(SaveDocument doc, byte[] raw)
        {
            doc.FormatId = "unreal-gvas";
            doc.FormatBadge = "Unreal Engine 4/5 (GVAS .sav)";

            // Scan for Unreal FString pattern: [int32 nameLen][ASCII Name\0][int32 typeLen][ASCII TypeProperty\0][int64 payloadSize][byte hasGuid (or BoolVal + hasGuid)]
            int count = 0;
            for (int pos = 16; pos < raw.Length - 24; pos++)
            {
                int typeStrLen = BitConverter.ToInt32(raw, pos);
                if (typeStrLen < 12 || typeStrLen > 20 || pos + 4 + typeStrLen >= raw.Length - 10)
                    continue;

                if (raw[pos + 4 + typeStrLen - 1] != 0) continue;

                string propType = Encoding.ASCII.GetString(raw, pos + 4, typeStrLen - 1);
                bool matched = false;
                for (int t = 0; t < UeSupportedProps.Length; t++)
                {
                    if (propType == UeSupportedProps[t]) { matched = true; break; }
                }
                if (!matched) continue;

                // Walk backwards to read the preceding FString property name: [int32 nameLen][nameChars\0]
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
        }

        private static string TryReadPrecedingFString(byte[] raw, int typeLenPos)
        {
            // Search backwards 2..96 bytes for [int32 len] where typeLenPos - (4 + len) == startPos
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
        // INI & XML ADAPTERS
        // =====================================================================

        private void ParseIniDocument(SaveDocument doc, string text)
        {
            doc.FormatId = "ini";
            doc.FormatBadge = "INI / Config Save";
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
                sb.Append('[').Append(sec.Key).AppendLine("]");
                Dictionary<string, object> kvMap = sec.Value as Dictionary<string, object>;
                if (kvMap != null)
                {
                    foreach (KeyValuePair<string, object> kv in kvMap)
                    {
                        sb.Append(kv.Key).Append('=').AppendLine(Convert.ToString(kv.Value, CultureInfo.InvariantCulture));
                    }
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private void ParseXmlDocument(SaveDocument doc, string xmlText)
        {
            XmlDocument xdoc = new XmlDocument();
            xdoc.LoadXml(xmlText);
            doc.FormatId = "xml";
            doc.FormatBadge = "XML / PlayerPrefs Save";
            Dictionary<string, object> flat = new Dictionary<string, object>();
            FlattenXmlNodes(xdoc.DocumentElement, "", flat);
            doc.ParsedRoot = flat;
            ExtractTreeFields(doc);
        }

        private static void FlattenXmlNodes(XmlNode node, string prefix, Dictionary<string, object> target)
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
                else target[nodeKey] = v;
            }
        }

        private static string RebuildXmlDocument(SaveDocument doc)
        {
            string xmlText = Encoding.UTF8.GetString(doc.RawBytes);
            XmlDocument xdoc = new XmlDocument();
            xdoc.LoadXml(xmlText);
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

            // Sort Smart Trainer fields to the top so user immediately sees Gold/HP/Level/Upgrades!
            doc.Fields.Sort(delegate(SaveField a, SaveField b)
            {
                if (a.IsSmartTrainer != b.IsSmartTrainer)
                    return a.IsSmartTrainer ? -1 : 1;
                return string.CompareOrdinal(a.Category, b.Category);
            });
        }

        private static void WalkJsonTree(object node, string currentPath, List<SaveField> output, ref int counter)
        {
            if (node == null || counter > 3500) return;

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

            // Leaf primitive!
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
                if (sf.Value.Length > 200) return; // skip huge serialized blobs
            }

            ClassifySmartTrainerField(sf);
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

        private static void ClassifySmartTrainerField(SaveField sf)
        {
            string probe = (sf.Path + " " + sf.Label).ToLowerInvariant();
            bool isNumericOrBool = (sf.ValueType == "int" || sf.ValueType == "float" || sf.ValueType == "bool");
            if (!isNumericOrBool) return;

            if (ContainsWord(probe, new string[] { "money", "gold", "cash", "currency", "coin", "coins", "funds", "haul", "credit", "credits", "dollar", "souls", "runes", "gems", "wealth", "wallet", "zenny", "gil" }))
            {
                sf.Category = "Economy";
                sf.IsSmartTrainer = true;
                sf.SuggestedMax = 9999999;
                sf.QuickAdd = 50000;
            }
            else if (ContainsWord(probe, new string[] { "health", "hp", "maxhp", "life", "lives", "stamina", "energy", "mana", "mp", "shield", "armor", "oxygen", "sanity", "gas", "god", "invincible" }))
            {
                sf.Category = "Survival";
                sf.IsSmartTrainer = true;
                sf.SuggestedMax = 9999;
                sf.QuickAdd = 500;
            }
            else if (ContainsWord(probe, new string[] { "level", "lvl", "exp", "xp", "rank", "skillpoint", "skillpoints", "statpoint", "talent", "wings", "prestige", "stage", "day" }))
            {
                sf.Category = "Progression";
                sf.IsSmartTrainer = true;
                sf.SuggestedMax = 999;
                sf.QuickAdd = 10;
            }
            else if (ContainsWord(probe, new string[] { "strength", "damage", "dmg", "attack", "atk", "power", "speed", "sprint", "jump", "range", "grab", "ammo", "blade", "durability", "upgrade", "battery", "crit", "defense", "def" }))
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
            // Strip Easy Save 3 internal "value." wrapper noise for cleaner UI cards
            string clean = path.Replace(".value.", " → ").Replace("value.", "").Replace("\\.", " ");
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
                if (b == 0) return null; // binary null byte
                if (b < 0x09 || (b > 0x0D && b < 0x20) || b == 0x7F) controlChars++;
            }
            if (controlChars > 0) return null;
            try
            {
                // Strict UTF-8 validation rejects random AES ciphertext / binary buffers immediately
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
            return Regex.IsMatch(s, @"(?m)^\s*\[[A-Za-z0-9_.\-\s]+\]\s*$") ||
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
