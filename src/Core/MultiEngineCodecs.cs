using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace AetherSave.Core
{
    /// <summary>
    /// Zero-dependency binary &amp; archive codecs for universal game save formats:
    ///   1. RFC 1950 Zlib (Deflate + Adler-32) — used by NaniNovel (.nson), Twine, Godot, Ren'Py persistent, and compressed UE4/UE5 GVAS
    ///   2. Ruby Marshal 4.8 AST Codec — lossless parser &amp; serializer for RPG Maker XP (.rxdata), VX (.rvdata), and VX Ace (.rvdata2)
    ///   3. Ren'Py (.save ZIP + Python Pickle Protocols 0..5) — lossless story/stat variable extractor &amp; frame-aware patcher
    ///   4. Godot Engine Binary Variant (FileAccess.store_var / var_to_bytes) — lossless Godot 3 &amp; 4 binary dictionary/array codec
    /// </summary>
    public static class MultiEngineCodecs
    {
        // =====================================================================
        // 1. ZLIB (RFC 1950: 2-BYTE HEADER + DEFLATE + 4-BYTE ADLER-32)
        // =====================================================================

        public static bool LooksLikeZlibHeader(byte[] data, int offset)
        {
            if (data == null || offset < 0 || offset + 6 >= data.Length) return false;
            byte cmf = data[offset];
            byte flg = data[offset + 1];
            if ((cmf & 0x0F) != 8) return false;          // Compression method 8 = Deflate
            if ((cmf >> 4) > 7) return false;             // Window size <= 32K
            if ((flg & 0x20) != 0) return false;          // No preset dictionary
            return (((cmf << 8) + flg) % 31) == 0;
        }

        public static byte[] TryDecompressZlib(byte[] data, int offset, int count)
        {
            if (!LooksLikeZlibHeader(data, offset) || count <= 6 || offset + count > data.Length)
                return null;

            try
            {
                int deflateLen = count - 6;
                using (MemoryStream ms = new MemoryStream(data, offset + 2, deflateLen))
                using (DeflateStream ds = new DeflateStream(ms, CompressionMode.Decompress))
                using (MemoryStream outMs = new MemoryStream())
                {
                    ds.CopyTo(outMs);
                    return outMs.ToArray();
                }
            }
            catch
            {
                return null;
            }
        }

        public static byte[] CompressZlib(byte[] plainBytes)
        {
            if (plainBytes == null) plainBytes = new byte[0];
            using (MemoryStream outMs = new MemoryStream())
            {
                // Standard Zlib default compression header: 0x78 0x9C (78*256 + 9C = 30876 = 31 * 996)
                outMs.WriteByte(0x78);
                outMs.WriteByte(0x9C);
                using (DeflateStream ds = new DeflateStream(outMs, CompressionLevel.Optimal, true))
                {
                    if (plainBytes.Length > 0)
                        ds.Write(plainBytes, 0, plainBytes.Length);
                }

                uint adler = ComputeAdler32(plainBytes);
                outMs.WriteByte((byte)((adler >> 24) & 0xFF));
                outMs.WriteByte((byte)((adler >> 16) & 0xFF));
                outMs.WriteByte((byte)((adler >> 8) & 0xFF));
                outMs.WriteByte((byte)(adler & 0xFF));
                return outMs.ToArray();
            }
        }

        public static uint ComputeAdler32(byte[] data)
        {
            const uint ModAdler = 65521;
            uint a = 1;
            uint b = 0;
            for (int i = 0; i < data.Length; i++)
            {
                a = (a + data[i]) % ModAdler;
                b = (b + a) % ModAdler;
            }
            return (b << 16) | a;
        }

        // =====================================================================
        // 2. RUBY MARSHAL 4.8 CODEC (RPG MAKER XP .rxdata / VX .rvdata / ACE .rvdata2)
        // =====================================================================

        public class RubyNode
        {
            public char Tag;
            public int IntVal;                     // 'i' Fixnum, ';' Symlink index, '@' ObjLink index
            public byte[] RawBytes;                // ':', '"', 'f', 'u', 'c', 'm', 'M', '/'
            public byte ExtraByte;                 // '/' Regexp options or 'l' Bignum sign
            public int ExtraInt;                   // 'l' Bignum word count
            public string ResolvedSymbol;          // Resolved name for ':' and ';'
            public RubyNode ClassSym;              // 'o', 'u', 'U', 'S', 'C', 'e'
            public RubyNode Inner;                 // 'I', 'U', 'C', 'e', '}' (default val)
            public List<RubyNode> ListItems;       // '['
            public List<KeyValuePair<RubyNode, RubyNode>> Pairs; // '{', '}', 'o', 'I', 'S'
        }

        public class RubyMarshalDocument
        {
            public RubyNode Root;
            public Dictionary<string, RubyNode> EditableByPath = new Dictionary<string, RubyNode>();
        }

        public static bool IsRubyMarshal(byte[] raw)
        {
            return raw != null && raw.Length >= 3 && raw[0] == 0x04 && raw[1] == 0x08;
        }

        /// <summary>
        /// Note: RPG Maker VX Ace (.rvdata2) save files actually concatenate MULTIPLE Marshal 4.8 streams
        /// in a single file (Header stream, Game_System, Game_Timer, ..., Game_Switches, Game_Variables, Game_SelfSwitches, Game_Actors, Game_Party, ...)!
        /// Supporting multi-stream Marshal files is critical for authentic RPG Maker XP/VX/VX Ace saves!
        /// </summary>
        public class RubyMultiStreamSave
        {
            public List<RubyNode> Streams = new List<RubyNode>();
            public Dictionary<string, RubyNode> EditableNodes = new Dictionary<string, RubyNode>();
        }

        public static RubyMultiStreamSave ParseRubyMarshalSave(byte[] raw)
        {
            if (!IsRubyMarshal(raw)) return null;
            RubyMultiStreamSave save = new RubyMultiStreamSave();
            using (MemoryStream ms = new MemoryStream(raw))
            {
                while (ms.Position < ms.Length)
                {
                    if (ms.Length - ms.Position < 3) break;
                    int maj = ms.ReadByte();
                    int min = ms.ReadByte();
                    if (maj != 0x04 || min != 0x08)
                        throw new InvalidDataException("Invalid Ruby Marshal stream version at offset " + (ms.Position - 2));

                    List<string> symTable = new List<string>();
                    RubyNode root = ReadRubyNode(ms, symTable, 0);
                    save.Streams.Add(root);
                }
            }

            if (save.Streams.Count == 0) return null;
            return save;
        }

        public static byte[] SerializeRubyMarshalSave(RubyMultiStreamSave save)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                for (int i = 0; i < save.Streams.Count; i++)
                {
                    ms.WriteByte(0x04);
                    ms.WriteByte(0x08);
                    WriteRubyNode(ms, save.Streams[i]);
                }
                return ms.ToArray();
            }
        }

        private static RubyNode ReadRubyNode(Stream s, List<string> symTable, int depth)
        {
            if (depth > 256) throw new InvalidDataException("Ruby Marshal nesting depth exceeded.");
            int b = s.ReadByte();
            if (b < 0) throw new EndOfStreamException("Unexpected EOF in Ruby Marshal stream.");

            char tag = (char)b;
            RubyNode node = new RubyNode();
            node.Tag = tag;

            switch (tag)
            {
                case '0': // nil
                case 'T': // true
                case 'F': // false
                    return node;

                case 'i': // Fixnum
                    node.IntVal = ReadRubyLong(s);
                    return node;

                case ':': // Symbol
                {
                    int len = ReadRubyLong(s);
                    node.RawBytes = ReadExact(s, len);
                    node.ResolvedSymbol = Encoding.UTF8.GetString(node.RawBytes);
                    symTable.Add(node.ResolvedSymbol);
                    return node;
                }

                case ';': // Symbol link
                {
                    int idx = ReadRubyLong(s);
                    node.IntVal = idx;
                    node.ResolvedSymbol = (idx >= 0 && idx < symTable.Count) ? symTable[idx] : ("sym_" + idx);
                    return node;
                }

                case '@': // Object link
                    node.IntVal = ReadRubyLong(s);
                    return node;

                case '"': // Raw String
                case 'f': // Float string
                case 'c': // Class
                case 'm': // Module
                case 'M': // Old Class/Module
                {
                    int len = ReadRubyLong(s);
                    node.RawBytes = ReadExact(s, len);
                    return node;
                }

                case '/': // Regexp
                {
                    int len = ReadRubyLong(s);
                    node.RawBytes = ReadExact(s, len);
                    int opt = s.ReadByte();
                    node.ExtraByte = opt >= 0 ? (byte)opt : (byte)0;
                    return node;
                }

                case 'l': // Bignum
                {
                    int sign = s.ReadByte();
                    int words = ReadRubyLong(s);
                    node.ExtraByte = (byte)sign;
                    node.ExtraInt = words;
                    node.RawBytes = ReadExact(s, words * 2);
                    return node;
                }

                case 'I': // Instance variables wrapper (typically wraps '"' String with :E encoding)
                {
                    node.Inner = ReadRubyNode(s, symTable, depth + 1);
                    int count = ReadRubyLong(s);
                    node.Pairs = new List<KeyValuePair<RubyNode, RubyNode>>(count);
                    for (int i = 0; i < count; i++)
                    {
                        RubyNode k = ReadRubyNode(s, symTable, depth + 1);
                        RubyNode v = ReadRubyNode(s, symTable, depth + 1);
                        node.Pairs.Add(new KeyValuePair<RubyNode, RubyNode>(k, v));
                    }
                    return node;
                }

                case '[': // Array
                {
                    int len = ReadRubyLong(s);
                    node.ListItems = new List<RubyNode>(Math.Min(len, 4096));
                    for (int i = 0; i < len; i++)
                        node.ListItems.Add(ReadRubyNode(s, symTable, depth + 1));
                    return node;
                }

                case '{': // Hash
                case '}': // Hash with default value
                {
                    int count = ReadRubyLong(s);
                    node.Pairs = new List<KeyValuePair<RubyNode, RubyNode>>(Math.Min(count, 4096));
                    for (int i = 0; i < count; i++)
                    {
                        RubyNode k = ReadRubyNode(s, symTable, depth + 1);
                        RubyNode v = ReadRubyNode(s, symTable, depth + 1);
                        node.Pairs.Add(new KeyValuePair<RubyNode, RubyNode>(k, v));
                    }
                    if (tag == '}')
                        node.Inner = ReadRubyNode(s, symTable, depth + 1);
                    return node;
                }

                case 'o': // Ruby Object (e.g., Game_Party, Game_Actor, RPG::Actor)
                case 'S': // Ruby Struct
                {
                    node.ClassSym = ReadRubyNode(s, symTable, depth + 1);
                    int count = ReadRubyLong(s);
                    node.Pairs = new List<KeyValuePair<RubyNode, RubyNode>>(Math.Min(count, 4096));
                    for (int i = 0; i < count; i++)
                    {
                        RubyNode k = ReadRubyNode(s, symTable, depth + 1);
                        RubyNode v = ReadRubyNode(s, symTable, depth + 1);
                        node.Pairs.Add(new KeyValuePair<RubyNode, RubyNode>(k, v));
                    }
                    return node;
                }

                case 'u': // User-defined _dump (e.g., RGSS Table, Color, Tone)
                {
                    node.ClassSym = ReadRubyNode(s, symTable, depth + 1);
                    int len = ReadRubyLong(s);
                    node.RawBytes = ReadExact(s, len);
                    return node;
                }

                case 'U': // User-defined marshal_dump
                case 'C': // Subclassed core type
                case 'e': // Module-extended object
                {
                    node.ClassSym = ReadRubyNode(s, symTable, depth + 1);
                    node.Inner = ReadRubyNode(s, symTable, depth + 1);
                    return node;
                }

                default:
                    throw new InvalidDataException("Unsupported Ruby Marshal opcode: 0x" + b.ToString("X2"));
            }
        }

        private static void WriteRubyNode(Stream s, RubyNode node)
        {
            s.WriteByte((byte)node.Tag);
            switch (node.Tag)
            {
                case '0':
                case 'T':
                case 'F':
                    return;

                case 'i':
                case ';':
                case '@':
                    WriteRubyLong(s, node.IntVal);
                    return;

                case ':':
                case '"':
                case 'f':
                case 'c':
                case 'm':
                case 'M':
                    WriteRubyLong(s, node.RawBytes.Length);
                    s.Write(node.RawBytes, 0, node.RawBytes.Length);
                    return;

                case '/':
                    WriteRubyLong(s, node.RawBytes.Length);
                    s.Write(node.RawBytes, 0, node.RawBytes.Length);
                    s.WriteByte(node.ExtraByte);
                    return;

                case 'l':
                    s.WriteByte(node.ExtraByte);
                    WriteRubyLong(s, node.ExtraInt);
                    s.Write(node.RawBytes, 0, node.RawBytes.Length);
                    return;

                case 'I':
                    WriteRubyNode(s, node.Inner);
                    WriteRubyLong(s, node.Pairs.Count);
                    for (int i = 0; i < node.Pairs.Count; i++)
                    {
                        WriteRubyNode(s, node.Pairs[i].Key);
                        WriteRubyNode(s, node.Pairs[i].Value);
                    }
                    return;

                case '[':
                    WriteRubyLong(s, node.ListItems.Count);
                    for (int i = 0; i < node.ListItems.Count; i++)
                        WriteRubyNode(s, node.ListItems[i]);
                    return;

                case '{':
                case '}':
                    WriteRubyLong(s, node.Pairs.Count);
                    for (int i = 0; i < node.Pairs.Count; i++)
                    {
                        WriteRubyNode(s, node.Pairs[i].Key);
                        WriteRubyNode(s, node.Pairs[i].Value);
                    }
                    if (node.Tag == '}')
                        WriteRubyNode(s, node.Inner);
                    return;

                case 'o':
                case 'S':
                    WriteRubyNode(s, node.ClassSym);
                    WriteRubyLong(s, node.Pairs.Count);
                    for (int i = 0; i < node.Pairs.Count; i++)
                    {
                        WriteRubyNode(s, node.Pairs[i].Key);
                        WriteRubyNode(s, node.Pairs[i].Value);
                    }
                    return;

                case 'u':
                    WriteRubyNode(s, node.ClassSym);
                    WriteRubyLong(s, node.RawBytes.Length);
                    s.Write(node.RawBytes, 0, node.RawBytes.Length);
                    return;

                case 'U':
                case 'C':
                case 'e':
                    WriteRubyNode(s, node.ClassSym);
                    WriteRubyNode(s, node.Inner);
                    return;
            }
        }

        public static int ReadRubyLong(Stream s)
        {
            int b = s.ReadByte();
            if (b < 0) throw new EndOfStreamException();
            sbyte c = (sbyte)(byte)b;
            if (c == 0) return 0;
            if (c > 0)
            {
                if (c > 4) return c - 5;
                int num = 0;
                for (int i = 0; i < c; i++)
                {
                    int nb = s.ReadByte();
                    if (nb < 0) throw new EndOfStreamException();
                    num |= (nb << (8 * i));
                }
                return num;
            }
            else
            {
                if (c < -4) return c + 5;
                int count = -c;
                int num = -1;
                for (int i = 0; i < count; i++)
                {
                    int nb = s.ReadByte();
                    if (nb < 0) throw new EndOfStreamException();
                    num &= ~(0xFF << (8 * i));
                    num |= (nb << (8 * i));
                }
                return num;
            }
        }

        public static void WriteRubyLong(Stream s, int val)
        {
            if (val == 0)
            {
                s.WriteByte(0);
                return;
            }
            if (val > 0 && val < 123)
            {
                s.WriteByte((byte)(val + 5));
                return;
            }
            if (val < 0 && val > -124)
            {
                s.WriteByte((byte)((val - 5) & 0xFF));
                return;
            }

            if (val > 0)
            {
                int len = 1;
                if (val > 0xFFFFFF) len = 4;
                else if (val > 0xFFFF) len = 3;
                else if (val > 0xFF) len = 2;

                s.WriteByte((byte)len);
                for (int i = 0; i < len; i++)
                    s.WriteByte((byte)((val >> (8 * i)) & 0xFF));
            }
            else
            {
                int len = 1;
                if (val < -16777216) len = 4;
                else if (val < -65536) len = 3;
                else if (val < -256) len = 2;

                s.WriteByte((byte)((-len) & 0xFF));
                for (int i = 0; i < len; i++)
                    s.WriteByte((byte)((val >> (8 * i)) & 0xFF));
            }
        }

        public static void ExtractRubyFields(RubyMultiStreamSave save, List<SaveField> fields)
        {
            int counter = 0;
            for (int i = 0; i < save.Streams.Count; i++)
            {
                RubyNode root = save.Streams[i];
                string prefix = (root.ClassSym != null && !string.IsNullOrEmpty(root.ClassSym.ResolvedSymbol))
                    ? root.ClassSym.ResolvedSymbol
                    : ("Stream" + (i + 1));
                WalkRubyNode(root, prefix, save, fields, ref counter, 0);
            }
        }

        private static void WalkRubyNode(
            RubyNode node,
            string path,
            RubyMultiStreamSave save,
            List<SaveField> fields,
            ref int counter,
            int depth)
        {
            if (node == null || depth > 24 || counter > 3500) return;

            if (node.Tag == 'o' || node.Tag == 'S')
            {
                for (int i = 0; i < node.Pairs.Count; i++)
                {
                    string rawKey = GetRubyKeyLabel(node.Pairs[i].Key, i);
                    string cleanKey = rawKey.StartsWith("@") ? rawKey.Substring(1) : rawKey;
                    string nextPath = string.IsNullOrEmpty(path) ? cleanKey : (path + "." + cleanKey);
                    WalkRubyNode(node.Pairs[i].Value, nextPath, save, fields, ref counter, depth + 1);
                }
                return;
            }

            if (node.Tag == '{' || node.Tag == '}')
            {
                int limit = Math.Min(node.Pairs.Count, 500);
                for (int i = 0; i < limit; i++)
                {
                    string keyLabel = GetRubyKeyLabel(node.Pairs[i].Key, i);
                    string nextPath = string.IsNullOrEmpty(path) ? keyLabel : (path + "[" + keyLabel + "]");
                    WalkRubyNode(node.Pairs[i].Value, nextPath, save, fields, ref counter, depth + 1);
                }
                return;
            }

            if (node.Tag == '[')
            {
                int limit = Math.Min(node.ListItems.Count, 500);
                for (int i = 0; i < limit; i++)
                {
                    if (node.ListItems[i] == null || node.ListItems[i].Tag == '0') continue;
                    WalkRubyNode(node.ListItems[i], path + "[" + i + "]", save, fields, ref counter, depth + 1);
                }
                return;
            }

            if (node.Tag == 'U' || node.Tag == 'C' || node.Tag == 'e')
            {
                WalkRubyNode(node.Inner, path, save, fields, ref counter, depth + 1);
                return;
            }

            // Leaf primitive values: Fixnum ('i'), Boolean ('T'/'F'), Float ('f'), String ('"' or 'I' wrapping '"')
            if (node.Tag == 'i')
            {
                string id = "rb_" + (counter++);
                save.EditableNodes[id] = node;
                fields.Add(BuildLeafField(id, path, "int", node.IntVal.ToString(CultureInfo.InvariantCulture)));
            }
            else if (node.Tag == 'T' || node.Tag == 'F')
            {
                string id = "rb_" + (counter++);
                save.EditableNodes[id] = node;
                fields.Add(BuildLeafField(id, path, "bool", node.Tag == 'T' ? "true" : "false"));
            }
            else if (node.Tag == 'f')
            {
                string fStr = Encoding.ASCII.GetString(node.RawBytes ?? new byte[0]);
                int nul = fStr.IndexOf('\0');
                if (nul >= 0) fStr = fStr.Substring(0, nul);
                double dv;
                if (double.TryParse(fStr, NumberStyles.Float, CultureInfo.InvariantCulture, out dv))
                {
                    string id = "rb_" + (counter++);
                    save.EditableNodes[id] = node;
                    fields.Add(BuildLeafField(id, path, "float", dv.ToString("R", CultureInfo.InvariantCulture)));
                }
            }
            else if (node.Tag == '"' || (node.Tag == 'I' && node.Inner != null && node.Inner.Tag == '"'))
            {
                RubyNode strNode = node.Tag == '"' ? node : node.Inner;
                string sVal = TrySafeUtf8(strNode.RawBytes);
                if (sVal != null && sVal.Length <= 120)
                {
                    string id = "rb_" + (counter++);
                    save.EditableNodes[id] = strNode;
                    fields.Add(BuildLeafField(id, path, "string", sVal));
                }
            }
        }

        public static void ApplyRubyEdit(RubyNode node, string newVal)
        {
            if (node == null) return;
            if (node.Tag == 'i')
            {
                long lv;
                if (long.TryParse(newVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv))
                {
                    // Clamp to 32-bit MRI Ruby RGSS1/2/3 Fixnum range so 'i' never turns into Bignum (preserving '@' links!)
                    if (lv > 1073741823L) lv = 1073741823L;
                    if (lv < -1073741824L) lv = -1073741824L;
                    node.IntVal = (int)lv;
                }
            }
            else if (node.Tag == 'T' || node.Tag == 'F')
            {
                bool bv = (newVal == "true" || newVal == "1" || newVal == "True");
                node.Tag = bv ? 'T' : 'F';
            }
            else if (node.Tag == 'f')
            {
                double dv;
                if (double.TryParse(newVal, NumberStyles.Float, CultureInfo.InvariantCulture, out dv))
                    node.RawBytes = Encoding.ASCII.GetBytes(dv.ToString("R", CultureInfo.InvariantCulture));
            }
            else if (node.Tag == '"')
            {
                node.RawBytes = Encoding.UTF8.GetBytes(newVal ?? "");
            }
        }

        private static string GetRubyKeyLabel(RubyNode k, int fallbackIdx)
        {
            if (k == null) return fallbackIdx.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(k.ResolvedSymbol)) return k.ResolvedSymbol;
            if (k.Tag == 'i') return k.IntVal.ToString(CultureInfo.InvariantCulture);
            if (k.Tag == '"') return TrySafeUtf8(k.RawBytes) ?? fallbackIdx.ToString(CultureInfo.InvariantCulture);
            if (k.Tag == 'I' && k.Inner != null && k.Inner.Tag == '"')
                return TrySafeUtf8(k.Inner.RawBytes) ?? fallbackIdx.ToString(CultureInfo.InvariantCulture);
            return fallbackIdx.ToString(CultureInfo.InvariantCulture);
        }

        // =====================================================================
        // 3. REN'PY (.save ZIP + PYTHON PICKLE PROTOCOLS 0..5) CODEC
        // =====================================================================

        public class PickleToken
        {
            public byte Opcode;
            public byte[] ArgBytes; // Exact raw bytes following the opcode (including length header if any)
            public string DecodedString;
        }

        public class RenpySaveSession
        {
            public bool IsZipSave;                 // true for .save ZIP, false for standalone persistent pickle
            public string LogCompression;          // "none", "zlib", "gzip"
            public List<PickleToken> Tokens = new List<PickleToken>();
            public Dictionary<string, int> ValueTokenIndexByFieldId = new Dictionary<string, int>();
        }

        public static bool IsRenpySaveZip(byte[] raw)
        {
            if (raw == null || raw.Length < 30 || raw[0] != 0x50 || raw[1] != 0x4B || raw[2] != 0x03 || raw[3] != 0x04)
                return false;
            try
            {
                using (MemoryStream ms = new MemoryStream(raw))
                using (ZipArchive za = new ZipArchive(ms, ZipArchiveMode.Read))
                {
                    return za.GetEntry("log") != null && (za.GetEntry("renpy_version") != null || za.GetEntry("extra_info") != null);
                }
            }
            catch
            {
                return false;
            }
        }

        public static RenpySaveSession TryParseRenpySave(byte[] raw, List<SaveField> fieldsOut)
        {
            bool isZip = IsRenpySaveZip(raw);
            byte[] logRaw = null;

            if (isZip)
            {
                using (MemoryStream ms = new MemoryStream(raw))
                using (ZipArchive za = new ZipArchive(ms, ZipArchiveMode.Read))
                {
                    ZipArchiveEntry logEntry = za.GetEntry("log");
                    if (logEntry == null) return null;
                    using (Stream es = logEntry.Open())
                    using (MemoryStream lms = new MemoryStream())
                    {
                        es.CopyTo(lms);
                        logRaw = lms.ToArray();
                    }
                }
            }
            else
            {
                return null;
            }

            string compMode = "none";
            byte[] pickleBytes = logRaw;
            if (logRaw.Length > 2 && logRaw[0] == 0x1F && logRaw[1] == 0x8B)
            {
                compMode = "gzip";
                using (MemoryStream ms = new MemoryStream(logRaw))
                using (GZipStream gz = new GZipStream(ms, CompressionMode.Decompress))
                using (MemoryStream outMs = new MemoryStream())
                {
                    gz.CopyTo(outMs);
                    pickleBytes = outMs.ToArray();
                }
            }
            else if (LooksLikeZlibHeader(logRaw, 0))
            {
                byte[] z = TryDecompressZlib(logRaw, 0, logRaw.Length);
                if (z != null)
                {
                    compMode = "zlib";
                    pickleBytes = z;
                }
            }

            List<PickleToken> tokens = TokenizePickle(pickleBytes);
            if (tokens == null || tokens.Count == 0) return null;

            RenpySaveSession session = new RenpySaveSession();
            session.IsZipSave = isZip;
            session.LogCompression = compMode;
            session.Tokens = tokens;

            ExtractRenpyVariablesFromTokens(session, fieldsOut);
            return session;
        }

        public static byte[] RebuildRenpySave(byte[] originalZipBytes, RenpySaveSession session, Dictionary<string, string> updates, List<SaveField> fields)
        {
            Dictionary<string, SaveField> fieldById = new Dictionary<string, SaveField>();
            for (int i = 0; i < fields.Count; i++) fieldById[fields[i].Id] = fields[i];

            foreach (KeyValuePair<string, string> kv in updates)
            {
                int tokIdx;
                SaveField sf;
                if (!session.ValueTokenIndexByFieldId.TryGetValue(kv.Key, out tokIdx)) continue;
                if (!fieldById.TryGetValue(kv.Key, out sf)) continue;

                PickleToken replacement = EncodePicklePrimitive(sf.ValueType, kv.Value);
                if (replacement != null)
                    session.Tokens[tokIdx] = replacement;
            }

            byte[] updatedPickle = SerializePickleTokens(session.Tokens);
            byte[] packedLog = updatedPickle;
            if (session.LogCompression == "zlib")
            {
                packedLog = CompressZlib(updatedPickle);
            }
            else if (session.LogCompression == "gzip")
            {
                using (MemoryStream outMs = new MemoryStream())
                {
                    using (GZipStream gz = new GZipStream(outMs, CompressionMode.Compress, true))
                    {
                        gz.Write(updatedPickle, 0, updatedPickle.Length);
                    }
                    packedLog = outMs.ToArray();
                }
            }

            using (MemoryStream inMs = new MemoryStream(originalZipBytes))
            using (ZipArchive inZip = new ZipArchive(inMs, ZipArchiveMode.Read))
            using (MemoryStream outZipMs = new MemoryStream())
            {
                using (ZipArchive outZip = new ZipArchive(outZipMs, ZipArchiveMode.Create, true))
                {
                    for (int i = 0; i < inZip.Entries.Count; i++)
                    {
                        ZipArchiveEntry srcEntry = inZip.Entries[i];
                        // Omit cryptographic signature entry on modified local save so Ren'Py loads updated store cleanly
                        if (srcEntry.FullName == "signatures") continue;

                        ZipArchiveEntry dstEntry = outZip.CreateEntry(srcEntry.FullName, CompressionLevel.Optimal);
                        using (Stream dstStream = dstEntry.Open())
                        {
                            if (srcEntry.FullName == "log")
                            {
                                dstStream.Write(packedLog, 0, packedLog.Length);
                            }
                            else
                            {
                                using (Stream srcStream = srcEntry.Open())
                                {
                                    srcStream.CopyTo(dstStream);
                                }
                            }
                        }
                    }
                }
                return outZipMs.ToArray();
            }
        }

        private static List<PickleToken> TokenizePickle(byte[] data)
        {
            if (data == null || data.Length < 2) return null;
            List<PickleToken> list = new List<PickleToken>();
            int pos = 0;

            while (pos < data.Length)
            {
                byte op = data[pos++];
                PickleToken tok = new PickleToken();
                tok.Opcode = op;

                if (op == (byte)'.') // STOP
                {
                    tok.ArgBytes = new byte[0];
                    list.Add(tok);
                    break;
                }

                // 0-byte argument opcodes
                if (op == '(' || op == '0' || op == '1' || op == '2' || op == 'N' || op == 'R' ||
                    op == ')' || op == ']' || op == '}' || op == 'a' || op == 'b' || op == 'd' ||
                    op == 'e' || op == 'l' || op == 'o' || op == 's' || op == 't' || op == 'u' ||
                    op == 'Q' || op == 0x81 || op == 0x85 || op == 0x86 || op == 0x87 ||
                    op == 0x88 || op == 0x89 || op == 0x8F || op == 0x90 || op == 0x91 ||
                    op == 0x92 || op == 0x93 || op == 0x94 || op == 0x97 || op == 0x98)
                {
                    tok.ArgBytes = new byte[0];
                    list.Add(tok);
                    continue;
                }

                // 1-byte argument opcodes: PROTO (0x80), BININT1 ('K'), BINGET ('h'), BINPUT ('q'), EXT1 (0x82)
                if (op == 0x80 || op == (byte)'K' || op == (byte)'h' || op == (byte)'q' || op == 0x82)
                {
                    if (pos + 1 > data.Length) return null;
                    tok.ArgBytes = Slice(data, pos, 1);
                    pos += 1;
                    list.Add(tok);
                    continue;
                }

                // 2-byte argument opcodes: BININT2 ('M'), EXT2 (0x83)
                if (op == (byte)'M' || op == 0x83)
                {
                    if (pos + 2 > data.Length) return null;
                    tok.ArgBytes = Slice(data, pos, 2);
                    pos += 2;
                    list.Add(tok);
                    continue;
                }

                // 4-byte argument opcodes: BININT ('J'), LONG_BINGET ('j'), LONG_BINPUT ('r'), EXT4 (0x84)
                if (op == (byte)'J' || op == (byte)'j' || op == (byte)'r' || op == 0x84)
                {
                    if (pos + 4 > data.Length) return null;
                    tok.ArgBytes = Slice(data, pos, 4);
                    pos += 4;
                    list.Add(tok);
                    continue;
                }

                // 8-byte argument opcodes: BINFLOAT ('G'), FRAME (0x95)
                if (op == (byte)'G' || op == 0x95)
                {
                    if (pos + 8 > data.Length) return null;
                    tok.ArgBytes = Slice(data, pos, 8);
                    pos += 8;
                    list.Add(tok);
                    continue;
                }

                // 1-byte length + N payload: SHORT_BINSTRING ('U'), SHORT_BINBYTES ('C'), SHORT_BINUNICODE (0x8C), LONG1 (0x8A)
                if (op == (byte)'U' || op == (byte)'C' || op == 0x8C || op == 0x8A)
                {
                    if (pos + 1 > data.Length) return null;
                    int n = data[pos];
                    if (pos + 1 + n > data.Length) return null;
                    tok.ArgBytes = Slice(data, pos, 1 + n);
                    if (op == (byte)'U' || op == 0x8C)
                        tok.DecodedString = TrySafeUtf8(Slice(data, pos + 1, n));
                    pos += 1 + n;
                    list.Add(tok);
                    continue;
                }

                // 4-byte length + N payload: BINSTRING ('T'), BINBYTES ('B'), BINUNICODE ('X'), LONG4 (0x8B)
                if (op == (byte)'T' || op == (byte)'B' || op == (byte)'X' || op == 0x8B)
                {
                    if (pos + 4 > data.Length) return null;
                    int n = BitConverter.ToInt32(data, pos);
                    if (n < 0 || pos + 4 + n > data.Length) return null;
                    tok.ArgBytes = Slice(data, pos, 4 + n);
                    if ((op == (byte)'T' || op == (byte)'X') && n <= 256)
                        tok.DecodedString = TrySafeUtf8(Slice(data, pos + 4, n));
                    pos += 4 + n;
                    list.Add(tok);
                    continue;
                }

                // 8-byte length + N payload: BINUNICODE8 (0x8D), BINBYTES8 (0x8E), BYTEARRAY8 (0x96)
                if (op == 0x8D || op == 0x8E || op == 0x96)
                {
                    if (pos + 8 > data.Length) return null;
                    long n64 = BitConverter.ToInt64(data, pos);
                    if (n64 < 0 || pos + 8 + n64 > data.Length) return null;
                    int n = (int)n64;
                    tok.ArgBytes = Slice(data, pos, 8 + n);
                    pos += 8 + n;
                    list.Add(tok);
                    continue;
                }

                // Single newline-terminated ASCII line: INT ('I'), LONG ('L'), FLOAT ('F'), STRING ('S'), UNICODE ('V'), PERSID ('P'), GET ('g'), PUT ('p')
                if (op == (byte)'I' || op == (byte)'L' || op == (byte)'F' || op == (byte)'S' ||
                    op == (byte)'V' || op == (byte)'P' || op == (byte)'g' || op == (byte)'p')
                {
                    int nl = FindByte(data, pos, (byte)'\n');
                    if (nl < 0) return null;
                    int len = (nl - pos) + 1;
                    tok.ArgBytes = Slice(data, pos, len);
                    pos += len;
                    list.Add(tok);
                    continue;
                }

                // Two newline-terminated ASCII lines: GLOBAL ('c'), INST ('i')
                if (op == (byte)'c' || op == (byte)'i')
                {
                    int nl1 = FindByte(data, pos, (byte)'\n');
                    if (nl1 < 0) return null;
                    int nl2 = FindByte(data, nl1 + 1, (byte)'\n');
                    if (nl2 < 0) return null;
                    int len = (nl2 - pos) + 1;
                    tok.ArgBytes = Slice(data, pos, len);
                    pos += len;
                    list.Add(tok);
                    continue;
                }

                // Unknown pickle opcode -> abort safely
                return null;
            }

            return list;
        }

        private static byte[] SerializePickleTokens(List<PickleToken> tokens)
        {
            // PEP 3154: Recompute exact 8-byte uint64 length for every Protocol 4/5 FRAME (0x95) opcode!
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Opcode != 0x95) continue;
                long frameLen = 0;
                for (int j = i + 1; j < tokens.Count; j++)
                {
                    if (tokens[j].Opcode == 0x95) break;
                    frameLen += 1 + (tokens[j].ArgBytes != null ? tokens[j].ArgBytes.Length : 0);
                }
                tokens[i].ArgBytes = BitConverter.GetBytes((ulong)frameLen);
            }

            using (MemoryStream ms = new MemoryStream())
            {
                for (int i = 0; i < tokens.Count; i++)
                {
                    ms.WriteByte(tokens[i].Opcode);
                    if (tokens[i].ArgBytes != null && tokens[i].ArgBytes.Length > 0)
                        ms.Write(tokens[i].ArgBytes, 0, tokens[i].ArgBytes.Length);
                }
                return ms.ToArray();
            }
        }

        private static void ExtractRenpyVariablesFromTokens(RenpySaveSession session, List<SaveField> fieldsOut)
        {
            List<PickleToken> toks = session.Tokens;
            HashSet<string> seenNames = new HashSet<string>(StringComparer.Ordinal);
            int counter = 0;

            for (int i = 0; i < toks.Count - 2; i++)
            {
                string key = toks[i].DecodedString;
                if (string.IsNullOrEmpty(key) || key.Length > 60) continue;
                if (!IsCleanVariableName(key)) continue;

                // Skip optional memoization token(s) after key string
                int vIdx = SkipMemoAndFrameTokens(toks, i + 1);
                if (vIdx >= toks.Count) continue;

                string vType;
                string vStr;
                if (!TryDecodePicklePrimitive(toks[vIdx], out vType, out vStr))
                    continue;

                // Confirm followed (after optional memo) by SETITEM ('s'), SETITEMS ('u'), or another dict entry key
                int afterVal = SkipMemoAndFrameTokens(toks, vIdx + 1);
                if (afterVal >= toks.Count) continue;
                byte nextOp = toks[afterVal].Opcode;
                bool inDictPattern = (nextOp == (byte)'s' || nextOp == (byte)'u' ||
                                      toks[afterVal].DecodedString != null || nextOp == (byte)'h' || nextOp == (byte)'j');
                if (!inDictPattern) continue;

                string uniqueKey = seenNames.Contains(key) ? (key + " #" + counter) : key;
                seenNames.Add(key);

                string id = "rpy_" + (counter++);
                session.ValueTokenIndexByFieldId[id] = vIdx;
                fieldsOut.Add(BuildLeafField(id, "store." + uniqueKey, vType, vStr));
            }
        }

        private static int SkipMemoAndFrameTokens(List<PickleToken> toks, int idx)
        {
            while (idx < toks.Count)
            {
                byte op = toks[idx].Opcode;
                if (op == 0x94 || op == (byte)'q' || op == (byte)'r' || op == (byte)'p' || op == 0x95)
                    idx++;
                else
                    break;
            }
            return idx;
        }

        private static bool IsCleanVariableName(string s)
        {
            if (string.IsNullOrEmpty(s) || s[0] == '_') return false;
            char c0 = s[0];
            if (!((c0 >= 'a' && c0 <= 'z') || (c0 >= 'A' && c0 <= 'Z'))) return false;
            for (int i = 1; i < s.Length; i++)
            {
                char c = s[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_'))
                    return false;
            }
            // Filter internal Ren'Py engine bookkeeping attributes
            if (s == "renpy" || s == "store" || s == " persistent" || s == "history" || s == "call_stack")
                return false;
            return true;
        }

        private static bool TryDecodePicklePrimitive(PickleToken tok, out string vType, out string vStr)
        {
            vType = null;
            vStr = null;
            byte op = tok.Opcode;

            if (op == 0x88) { vType = "bool"; vStr = "true"; return true; }
            if (op == 0x89) { vType = "bool"; vStr = "false"; return true; }
            if (op == (byte)'K') { vType = "int"; vStr = tok.ArgBytes[0].ToString(CultureInfo.InvariantCulture); return true; }
            if (op == (byte)'M') { vType = "int"; vStr = BitConverter.ToUInt16(tok.ArgBytes, 0).ToString(CultureInfo.InvariantCulture); return true; }
            if (op == (byte)'J') { vType = "int"; vStr = BitConverter.ToInt32(tok.ArgBytes, 0).ToString(CultureInfo.InvariantCulture); return true; }
            if (op == (byte)'I')
            {
                string line = Encoding.ASCII.GetString(tok.ArgBytes).Trim();
                if (line == "01") { vType = "bool"; vStr = "true"; return true; }
                if (line == "00") { vType = "bool"; vStr = "false"; return true; }
                long lv;
                if (long.TryParse(line, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv))
                {
                    vType = "int";
                    vStr = lv.ToString(CultureInfo.InvariantCulture);
                    return true;
                }
            }
            if (op == (byte)'G')
            {
                // Big-endian IEEE 754 double
                byte[] be = new byte[8];
                Array.Copy(tok.ArgBytes, 0, be, 0, 8);
                if (BitConverter.IsLittleEndian) Array.Reverse(be);
                double dv = BitConverter.ToDouble(be, 0);
                if (!double.IsNaN(dv) && !double.IsInfinity(dv))
                {
                    vType = "float";
                    vStr = dv.ToString("R", CultureInfo.InvariantCulture);
                    return true;
                }
            }
            if ((op == 0x8C || op == (byte)'X' || op == (byte)'U') && tok.DecodedString != null && tok.DecodedString.Length <= 80)
            {
                vType = "string";
                vStr = tok.DecodedString;
                return true;
            }
            return false;
        }

        private static PickleToken EncodePicklePrimitive(string vType, string newVal)
        {
            PickleToken tok = new PickleToken();
            if (vType == "bool")
            {
                bool bv = (newVal == "true" || newVal == "1" || newVal == "True");
                tok.Opcode = bv ? (byte)0x88 : (byte)0x89;
                tok.ArgBytes = new byte[0];
                return tok;
            }
            if (vType == "int")
            {
                long lv;
                if (!long.TryParse(newVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv)) lv = 0;
                if (lv >= 0 && lv <= 255)
                {
                    tok.Opcode = (byte)'K';
                    tok.ArgBytes = new byte[] { (byte)lv };
                    return tok;
                }
                if (lv >= 0 && lv <= 65535)
                {
                    tok.Opcode = (byte)'M';
                    tok.ArgBytes = BitConverter.GetBytes((ushort)lv);
                    return tok;
                }
                if (lv >= int.MinValue && lv <= int.MaxValue)
                {
                    tok.Opcode = (byte)'J';
                    tok.ArgBytes = BitConverter.GetBytes((int)lv);
                    return tok;
                }
                // 64-bit LONG1 (0x8A + 1-byte len + 8-byte LE two's complement)
                tok.Opcode = 0x8A;
                byte[] b8 = BitConverter.GetBytes(lv);
                tok.ArgBytes = new byte[9];
                tok.ArgBytes[0] = 8;
                Array.Copy(b8, 0, tok.ArgBytes, 1, 8);
                return tok;
            }
            if (vType == "float")
            {
                double dv;
                if (!double.TryParse(newVal, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) dv = 0.0;
                byte[] be = BitConverter.GetBytes(dv);
                if (BitConverter.IsLittleEndian) Array.Reverse(be);
                tok.Opcode = (byte)'G';
                tok.ArgBytes = be;
                return tok;
            }

            // String -> BINUNICODE ('X' + 4-byte LE len + UTF-8 bytes, supported in Protocols 1..5!)
            byte[] utf8 = Encoding.UTF8.GetBytes(newVal ?? "");
            if (utf8.Length <= 255)
            {
                tok.Opcode = 0x8C; // SHORT_BINUNICODE ( smaller; note: if proto 2, 'X' is universal across proto 1..5! )
                // Use 'X' (BINUNICODE) because it is valid in Python 2 (Proto 1/2) AND Python 3 (Proto 3/4/5)!
            }
            tok.Opcode = (byte)'X';
            tok.ArgBytes = new byte[4 + utf8.Length];
            Array.Copy(BitConverter.GetBytes(utf8.Length), 0, tok.ArgBytes, 0, 4);
            Array.Copy(utf8, 0, tok.ArgBytes, 4, utf8.Length);
            tok.DecodedString = newVal ?? "";
            return tok;
        }

        // =====================================================================
        // 4. GODOT ENGINE BINARY VARIANT (FileAccess.store_var / var_to_bytes)
        // =====================================================================

        public class GodotVarNode
        {
            public uint TypeHeader;     // Preserves exact Godot 3 vs 4 type ID & 64-bit flags
            public int TypeId { get { return (int)(TypeHeader & 0xFF); } }
            public bool Is64Bit { get { return ((TypeHeader >> 16) & 1) != 0; } }
            public long IntVal;
            public double FloatVal;
            public bool BoolVal;
            public string StrVal;
            public List<GodotVarNode> ArrayItems;
            public List<KeyValuePair<GodotVarNode, GodotVarNode>> DictPairs;
        }

        public class GodotBinaryDocument
        {
            public bool HasLengthPrefix; // true = FileAccess.store_var(), false = raw var_to_bytes()
            public bool IsGodot4;
            public GodotVarNode Root;
            public Dictionary<string, GodotVarNode> EditableById = new Dictionary<string, GodotVarNode>();
        }

        public static GodotBinaryDocument TryParseGodotBinary(byte[] raw, List<SaveField> fieldsOut)
        {
            if (raw == null || raw.Length < 8) return null;

            bool hasPrefix = false;
            int pos = 0;
            uint firstU32 = BitConverter.ToUInt32(raw, 0);
            if (firstU32 == (uint)(raw.Length - 4))
            {
                hasPrefix = true;
                pos = 4;
            }

            uint rootHdr = BitConverter.ToUInt32(raw, pos);
            int rootType = (int)(rootHdr & 0xFF);
            uint rootFlags = rootHdr >> 16;
            // Root of a Godot binary save must be Dictionary (18 in Godot 3, 27 in Godot 4) or Array (19 / 28) with valid flags
            if (rootFlags != 0 || (rootType != 18 && rootType != 27 && rootType != 19 && rootType != 28))
                return null;

            try
            {
                GodotVarNode root = ReadGodotVariant(raw, ref pos, 0);
                if (root == null || pos != raw.Length) return null;

                GodotBinaryDocument gdoc = new GodotBinaryDocument();
                gdoc.HasLengthPrefix = hasPrefix;
                gdoc.IsGodot4 = (rootType == 27 || rootType == 28);
                gdoc.Root = root;

                int counter = 0;
                WalkGodotVariant(root, "", gdoc, fieldsOut, ref counter);
                if (fieldsOut.Count == 0) return null;
                return gdoc;
            }
            catch
            {
                return null;
            }
        }

        public static byte[] SerializeGodotBinary(GodotBinaryDocument gdoc)
        {
            byte[] payload;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                WriteGodotVariant(bw, gdoc.Root);
                payload = ms.ToArray();
            }

            if (!gdoc.HasLengthPrefix) return payload;

            byte[] full = new byte[4 + payload.Length];
            Array.Copy(BitConverter.GetBytes((uint)payload.Length), 0, full, 0, 4);
            Array.Copy(payload, 0, full, 4, payload.Length);
            return full;
        }

        public static void ApplyGodotEdit(GodotVarNode node, string newVal)
        {
            if (node == null) return;
            int t = node.TypeId;
            if (t == 1)
            {
                node.BoolVal = (newVal == "true" || newVal == "1" || newVal == "True");
            }
            else if (t == 2)
            {
                long lv;
                if (long.TryParse(newVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv))
                {
                    node.IntVal = lv;
                    if (lv > int.MaxValue || lv < int.MinValue)
                        node.TypeHeader = 2u | (1u << 16); // auto-promote to 64-bit Godot Int if needed
                }
            }
            else if (t == 3)
            {
                double dv;
                if (double.TryParse(newVal, NumberStyles.Float, CultureInfo.InvariantCulture, out dv))
                    node.FloatVal = dv;
            }
            else if (t == 4)
            {
                node.StrVal = newVal ?? "";
            }
        }

        private static GodotVarNode ReadGodotVariant(byte[] data, ref int pos, int depth)
        {
            if (depth > 64 || pos + 4 > data.Length) return null;
            uint hdr = BitConverter.ToUInt32(data, pos);
            pos += 4;

            int t = (int)(hdr & 0xFF);
            bool is64 = ((hdr >> 16) & 1) != 0;
            GodotVarNode n = new GodotVarNode();
            n.TypeHeader = hdr;

            if (t == 0) return n; // NIL

            if (t == 1) // BOOL
            {
                if (pos + 4 > data.Length) return null;
                n.BoolVal = BitConverter.ToInt32(data, pos) != 0;
                pos += 4;
                return n;
            }
            if (t == 2) // INT
            {
                if (is64)
                {
                    if (pos + 8 > data.Length) return null;
                    n.IntVal = BitConverter.ToInt64(data, pos);
                    pos += 8;
                }
                else
                {
                    if (pos + 4 > data.Length) return null;
                    n.IntVal = BitConverter.ToInt32(data, pos);
                    pos += 4;
                }
                return n;
            }
            if (t == 3) // FLOAT
            {
                if (is64)
                {
                    if (pos + 8 > data.Length) return null;
                    n.FloatVal = BitConverter.ToDouble(data, pos);
                    pos += 8;
                }
                else
                {
                    if (pos + 4 > data.Length) return null;
                    n.FloatVal = BitConverter.ToSingle(data, pos);
                    pos += 4;
                }
                return n;
            }
            if (t == 4) // STRING (4-byte aligned)
            {
                if (pos + 4 > data.Length) return null;
                int byteLen = BitConverter.ToInt32(data, pos);
                pos += 4;
                if (byteLen < 0 || pos + byteLen > data.Length) return null;
                n.StrVal = Encoding.UTF8.GetString(data, pos, byteLen);
                pos += byteLen;
                int pad = (4 - (byteLen % 4)) % 4;
                if (pos + pad > data.Length) return null;
                pos += pad;
                return n;
            }
            if (t == 18 || t == 27) // DICTIONARY (Godot 3 = 18, Godot 4 = 27)
            {
                if (pos + 4 > data.Length) return null;
                int count = (int)(BitConverter.ToUInt32(data, pos) & 0x7FFFFFFFu);
                pos += 4;
                if (count < 0 || count > 50000) return null;
                n.DictPairs = new List<KeyValuePair<GodotVarNode, GodotVarNode>>(Math.Min(count, 1024));
                for (int i = 0; i < count; i++)
                {
                    GodotVarNode k = ReadGodotVariant(data, ref pos, depth + 1);
                    if (k == null) return null;
                    GodotVarNode v = ReadGodotVariant(data, ref pos, depth + 1);
                    if (v == null) return null;
                    n.DictPairs.Add(new KeyValuePair<GodotVarNode, GodotVarNode>(k, v));
                }
                return n;
            }
            if (t == 19 || t == 28) // ARRAY (Godot 3 = 19, Godot 4 = 28)
            {
                if ((hdr >> 16) != 0) return null; // skip typed container flags cleanly
                if (pos + 4 > data.Length) return null;
                int count = (int)(BitConverter.ToUInt32(data, pos) & 0x7FFFFFFFu);
                pos += 4;
                if (count < 0 || count > 50000) return null;
                n.ArrayItems = new List<GodotVarNode>(Math.Min(count, 1024));
                for (int i = 0; i < count; i++)
                {
                    GodotVarNode item = ReadGodotVariant(data, ref pos, depth + 1);
                    if (item == null) return null;
                    n.ArrayItems.Add(item);
                }
                return n;
            }

            return null;
        }

        private static void WriteGodotVariant(BinaryWriter bw, GodotVarNode n)
        {
            bw.Write(n.TypeHeader);
            int t = n.TypeId;
            if (t == 0) return;
            if (t == 1)
            {
                bw.Write(n.BoolVal ? 1 : 0);
                return;
            }
            if (t == 2)
            {
                if (n.Is64Bit) bw.Write(n.IntVal);
                else bw.Write((int)n.IntVal);
                return;
            }
            if (t == 3)
            {
                if (n.Is64Bit) bw.Write(n.FloatVal);
                else bw.Write((float)n.FloatVal);
                return;
            }
            if (t == 4)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(n.StrVal ?? "");
                bw.Write(utf8.Length);
                if (utf8.Length > 0) bw.Write(utf8);
                int pad = (4 - (utf8.Length % 4)) % 4;
                for (int p = 0; p < pad; p++) bw.Write((byte)0);
                return;
            }
            if (t == 18 || t == 27)
            {
                bw.Write((uint)n.DictPairs.Count);
                for (int i = 0; i < n.DictPairs.Count; i++)
                {
                    WriteGodotVariant(bw, n.DictPairs[i].Key);
                    WriteGodotVariant(bw, n.DictPairs[i].Value);
                }
                return;
            }
            if (t == 19 || t == 28)
            {
                bw.Write((uint)n.ArrayItems.Count);
                for (int i = 0; i < n.ArrayItems.Count; i++)
                    WriteGodotVariant(bw, n.ArrayItems[i]);
            }
        }

        private static void WalkGodotVariant(
            GodotVarNode n,
            string path,
            GodotBinaryDocument gdoc,
            List<SaveField> fieldsOut,
            ref int counter)
        {
            if (n == null || counter > 3500) return;
            int t = n.TypeId;

            if (t == 18 || t == 27)
            {
                for (int i = 0; i < n.DictPairs.Count; i++)
                {
                    string kStr = GodotKeyToString(n.DictPairs[i].Key, i);
                    string next = string.IsNullOrEmpty(path) ? kStr : (path + "." + kStr);
                    WalkGodotVariant(n.DictPairs[i].Value, next, gdoc, fieldsOut, ref counter);
                }
                return;
            }
            if (t == 19 || t == 28)
            {
                int limit = Math.Min(n.ArrayItems.Count, 500);
                for (int i = 0; i < limit; i++)
                    WalkGodotVariant(n.ArrayItems[i], path + "[" + i + "]", gdoc, fieldsOut, ref counter);
                return;
            }

            if (t == 1)
            {
                string id = "gd_" + (counter++);
                gdoc.EditableById[id] = n;
                fieldsOut.Add(BuildLeafField(id, path, "bool", n.BoolVal ? "true" : "false"));
            }
            else if (t == 2)
            {
                string id = "gd_" + (counter++);
                gdoc.EditableById[id] = n;
                fieldsOut.Add(BuildLeafField(id, path, "int", n.IntVal.ToString(CultureInfo.InvariantCulture)));
            }
            else if (t == 3)
            {
                string id = "gd_" + (counter++);
                gdoc.EditableById[id] = n;
                fieldsOut.Add(BuildLeafField(id, path, "float", n.FloatVal.ToString("R", CultureInfo.InvariantCulture)));
            }
            else if (t == 4 && n.StrVal != null && n.StrVal.Length <= 150)
            {
                string id = "gd_" + (counter++);
                gdoc.EditableById[id] = n;
                fieldsOut.Add(BuildLeafField(id, path, "string", n.StrVal));
            }
        }

        private static string GodotKeyToString(GodotVarNode k, int idx)
        {
            if (k == null) return idx.ToString(CultureInfo.InvariantCulture);
            if (k.TypeId == 4) return k.StrVal ?? idx.ToString(CultureInfo.InvariantCulture);
            if (k.TypeId == 2) return k.IntVal.ToString(CultureInfo.InvariantCulture);
            return idx.ToString(CultureInfo.InvariantCulture);
        }

        // =====================================================================
        // SHARED HELPERS
        // =====================================================================

        private static SaveField BuildLeafField(string id, string path, string vType, string val)
        {
            SaveField sf = new SaveField();
            sf.Id = id;
            sf.Path = path;
            sf.Label = HumanizeFieldPath(path);
            sf.ValueType = vType;
            sf.Value = val;
            return sf;
        }

        public static string HumanizeFieldPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "Value";
            string clean = path.Replace(".value.", " → ").Replace("value.", "").Replace("store.", "");
            string[] parts = clean.Split('.');
            if (parts.Length <= 2) return clean.Replace(" → ", " -> ").Replace("->", "→");
            return parts[parts.Length - 2] + " → " + parts[parts.Length - 1];
        }

        private static byte[] ReadExact(Stream s, int len)
        {
            if (len < 0 || len > 64 * 1024 * 1024)
                throw new InvalidDataException("Invalid length in binary save stream: " + len);
            byte[] buf = new byte[len];
            int read = 0;
            while (read < len)
            {
                int r = s.Read(buf, read, len - read);
                if (r <= 0) throw new EndOfStreamException();
                read += r;
            }
            return buf;
        }

        private static byte[] Slice(byte[] src, int offset, int len)
        {
            byte[] dst = new byte[len];
            Array.Copy(src, offset, dst, 0, len);
            return dst;
        }

        private static int FindByte(byte[] data, int start, byte target)
        {
            for (int i = start; i < data.Length; i++)
                if (data[i] == target) return i;
            return -1;
        }

        private static string TrySafeUtf8(byte[] bytes)
        {
            if (bytes == null) return null;
            if (bytes.Length == 0) return "";
            for (int i = 0; i < Math.Min(bytes.Length, 256); i++)
            {
                byte b = bytes[i];
                if (b == 0) return null;
            }
            try
            {
                UTF8Encoding strict = new UTF8Encoding(false, true);
                return strict.GetString(bytes);
            }
            catch
            {
                return null;
            }
        }
    }
}
