using System;
using System.Collections.Generic;
using System.Text;

namespace AetherSave.Core
{
    /// <summary>
    /// Pure C# implementation of Pieroxy's LZ-String Base64 compression/decompression,
    /// used natively by RPG Maker MV (.rpgsave) and hundreds of HTML5/NW.js indie games.
    /// </summary>
    public static class LzString
    {
        private const string KeyStrBase64 = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/=";

        public static string CompressToBase64(string input)
        {
            if (input == null) return "";
            string res = Compress(input, 6, delegate(int a) { return KeyStrBase64[a]; });
            switch (res.Length % 4)
            {
                case 0: return res;
                case 1: return res + "===";
                case 2: return res + "==";
                case 3: return res + "=";
                default: return res;
            }
        }

        public static string DecompressFromBase64(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            input = input.Trim();
            Dictionary<char, int> baseReverseDic = new Dictionary<char, int>();
            for (int i = 0; i < KeyStrBase64.Length; i++)
                baseReverseDic[KeyStrBase64[i]] = i;

            return Decompress(input.Length, 32, delegate(int index)
            {
                if (index >= input.Length) return 0;
                char ch = input[index];
                int val;
                return baseReverseDic.TryGetValue(ch, out val) ? val : 0;
            });
        }

        private delegate char GetCharFromInt(int a);
        private delegate int GetNextValue(int index);

        private static string Compress(string uncompressed, int bitsPerChar, GetCharFromInt getCharFromInt)
        {
            if (uncompressed == null) return "";
            int i, value;
            Dictionary<string, int> contextDictionary = new Dictionary<string, int>();
            HashSet<string> contextDictionaryToCreate = new HashSet<string>();
            string contextC = "";
            string contextWc = "";
            string contextW = "";
            double contextEnlargeIn = 2d;
            int contextDictSize = 3;
            int contextNumBits = 2;
            StringBuilder contextData = new StringBuilder();
            int contextDataVal = 0;
            int contextDataPosition = 0;

            for (int ii = 0; ii < uncompressed.Length; ii++)
            {
                contextC = uncompressed[ii].ToString();
                if (!contextDictionary.ContainsKey(contextC))
                {
                    contextDictionary[contextC] = contextDictSize++;
                    contextDictionaryToCreate.Add(contextC);
                }

                contextWc = contextW + contextC;
                if (contextDictionary.ContainsKey(contextWc))
                {
                    contextW = contextWc;
                }
                else
                {
                    if (contextDictionaryToCreate.Contains(contextW))
                    {
                        if (contextW[0] < 256)
                        {
                            for (i = 0; i < contextNumBits; i++)
                            {
                                contextDataVal = (contextDataVal << 1);
                                if (contextDataPosition == bitsPerChar - 1)
                                {
                                    contextDataPosition = 0;
                                    contextData.Append(getCharFromInt(contextDataVal));
                                    contextDataVal = 0;
                                }
                                else contextDataPosition++;
                            }
                            value = contextW[0];
                            for (i = 0; i < 8; i++)
                            {
                                contextDataVal = (contextDataVal << 1) | (value & 1);
                                if (contextDataPosition == bitsPerChar - 1)
                                {
                                    contextDataPosition = 0;
                                    contextData.Append(getCharFromInt(contextDataVal));
                                    contextDataVal = 0;
                                }
                                else contextDataPosition++;
                                value = value >> 1;
                            }
                        }
                        else
                        {
                            value = 1;
                            for (i = 0; i < contextNumBits; i++)
                            {
                                contextDataVal = (contextDataVal << 1) | value;
                                if (contextDataPosition == bitsPerChar - 1)
                                {
                                    contextDataPosition = 0;
                                    contextData.Append(getCharFromInt(contextDataVal));
                                    contextDataVal = 0;
                                }
                                else contextDataPosition++;
                                value = 0;
                            }
                            value = contextW[0];
                            for (i = 0; i < 16; i++)
                            {
                                contextDataVal = (contextDataVal << 1) | (value & 1);
                                if (contextDataPosition == bitsPerChar - 1)
                                {
                                    contextDataPosition = 0;
                                    contextData.Append(getCharFromInt(contextDataVal));
                                    contextDataVal = 0;
                                }
                                else contextDataPosition++;
                                value = value >> 1;
                            }
                        }
                        contextEnlargeIn--;
                        if (contextEnlargeIn == 0)
                        {
                            contextEnlargeIn = Math.Pow(2, contextNumBits);
                            contextNumBits++;
                        }
                        contextDictionaryToCreate.Remove(contextW);
                    }
                    else
                    {
                        value = contextDictionary[contextW];
                        for (i = 0; i < contextNumBits; i++)
                        {
                            contextDataVal = (contextDataVal << 1) | (value & 1);
                            if (contextDataPosition == bitsPerChar - 1)
                            {
                                contextDataPosition = 0;
                                contextData.Append(getCharFromInt(contextDataVal));
                                contextDataVal = 0;
                            }
                            else contextDataPosition++;
                            value = value >> 1;
                        }
                    }
                    contextEnlargeIn--;
                    if (contextEnlargeIn == 0)
                    {
                        contextEnlargeIn = Math.Pow(2, contextNumBits);
                        contextNumBits++;
                    }
                    contextDictionary[contextWc] = contextDictSize++;
                    contextW = contextC;
                }
            }

            if (contextW != "")
            {
                if (contextDictionaryToCreate.Contains(contextW))
                {
                    if (contextW[0] < 256)
                    {
                        for (i = 0; i < contextNumBits; i++)
                        {
                            contextDataVal = (contextDataVal << 1);
                            if (contextDataPosition == bitsPerChar - 1)
                            {
                                contextDataPosition = 0;
                                contextData.Append(getCharFromInt(contextDataVal));
                                contextDataVal = 0;
                            }
                            else contextDataPosition++;
                        }
                        value = contextW[0];
                        for (i = 0; i < 8; i++)
                        {
                            contextDataVal = (contextDataVal << 1) | (value & 1);
                            if (contextDataPosition == bitsPerChar - 1)
                            {
                                contextDataPosition = 0;
                                contextData.Append(getCharFromInt(contextDataVal));
                                contextDataVal = 0;
                            }
                            else contextDataPosition++;
                            value = value >> 1;
                        }
                    }
                    else
                    {
                        value = 1;
                        for (i = 0; i < contextNumBits; i++)
                        {
                            contextDataVal = (contextDataVal << 1) | value;
                            if (contextDataPosition == bitsPerChar - 1)
                            {
                                contextDataPosition = 0;
                                contextData.Append(getCharFromInt(contextDataVal));
                                contextDataVal = 0;
                            }
                            else contextDataPosition++;
                            value = 0;
                        }
                        value = contextW[0];
                        for (i = 0; i < 16; i++)
                        {
                            contextDataVal = (contextDataVal << 1) | (value & 1);
                            if (contextDataPosition == bitsPerChar - 1)
                            {
                                contextDataPosition = 0;
                                contextData.Append(getCharFromInt(contextDataVal));
                                contextDataVal = 0;
                            }
                            else contextDataPosition++;
                            value = value >> 1;
                        }
                    }
                    contextEnlargeIn--;
                    if (contextEnlargeIn == 0)
                    {
                        contextEnlargeIn = Math.Pow(2, contextNumBits);
                        contextNumBits++;
                    }
                    contextDictionaryToCreate.Remove(contextW);
                }
                else
                {
                    value = contextDictionary[contextW];
                    for (i = 0; i < contextNumBits; i++)
                    {
                        contextDataVal = (contextDataVal << 1) | (value & 1);
                        if (contextDataPosition == bitsPerChar - 1)
                        {
                            contextDataPosition = 0;
                            contextData.Append(getCharFromInt(contextDataVal));
                            contextDataVal = 0;
                        }
                        else contextDataPosition++;
                        value = value >> 1;
                    }
                }
                contextEnlargeIn--;
                if (contextEnlargeIn == 0)
                {
                    contextEnlargeIn = Math.Pow(2, contextNumBits);
                    contextNumBits++;
                }
            }

            value = 2;
            for (i = 0; i < contextNumBits; i++)
            {
                contextDataVal = (contextDataVal << 1) | (value & 1);
                if (contextDataPosition == bitsPerChar - 1)
                {
                    contextDataPosition = 0;
                    contextData.Append(getCharFromInt(contextDataVal));
                    contextDataVal = 0;
                }
                else contextDataPosition++;
                value = value >> 1;
            }

            while (true)
            {
                contextDataVal = (contextDataVal << 1);
                if (contextDataPosition == bitsPerChar - 1)
                {
                    contextData.Append(getCharFromInt(contextDataVal));
                    break;
                }
                else contextDataPosition++;
            }
            return contextData.ToString();
        }

        private class DecData
        {
            public int Val;
            public int Position;
            public int Index;
        }

        private static string Decompress(int length, int resetValue, GetNextValue getNextValue)
        {
            Dictionary<int, string> dictionary = new Dictionary<int, string>();
            int next;
            double enlargeIn = 4;
            int dictSize = 4;
            int numBits = 3;
            string entry = "";
            StringBuilder result = new StringBuilder();
            string w;
            int bits, resb, maxpower, power;
            string c = "";

            DecData data = new DecData();
            data.Val = getNextValue(0);
            data.Position = resetValue;
            data.Index = 1;

            for (int i = 0; i < 3; i++) dictionary[i] = i.ToString();

            bits = 0;
            maxpower = (int)Math.Pow(2, 2);
            power = 1;
            while (power != maxpower)
            {
                resb = data.Val & data.Position;
                data.Position >>= 1;
                if (data.Position == 0)
                {
                    data.Position = resetValue;
                    data.Val = getNextValue(data.Index++);
                }
                bits |= (resb > 0 ? 1 : 0) * power;
                power <<= 1;
            }

            switch (next = bits)
            {
                case 0:
                    bits = 0; maxpower = (int)Math.Pow(2, 8); power = 1;
                    while (power != maxpower)
                    {
                        resb = data.Val & data.Position;
                        data.Position >>= 1;
                        if (data.Position == 0) { data.Position = resetValue; data.Val = getNextValue(data.Index++); }
                        bits |= (resb > 0 ? 1 : 0) * power;
                        power <<= 1;
                    }
                    c = ((char)bits).ToString();
                    break;
                case 1:
                    bits = 0; maxpower = (int)Math.Pow(2, 16); power = 1;
                    while (power != maxpower)
                    {
                        resb = data.Val & data.Position;
                        data.Position >>= 1;
                        if (data.Position == 0) { data.Position = resetValue; data.Val = getNextValue(data.Index++); }
                        bits |= (resb > 0 ? 1 : 0) * power;
                        power <<= 1;
                    }
                    c = ((char)bits).ToString();
                    break;
                case 2:
                    return "";
            }
            dictionary[3] = c;
            w = c;
            result.Append(c);

            while (true)
            {
                if (data.Index > length) return "";

                bits = 0;
                maxpower = (int)Math.Pow(2, numBits);
                power = 1;
                while (power != maxpower)
                {
                    resb = data.Val & data.Position;
                    data.Position >>= 1;
                    if (data.Position == 0) { data.Position = resetValue; data.Val = getNextValue(data.Index++); }
                    bits |= (resb > 0 ? 1 : 0) * power;
                    power <<= 1;
                }

                int cc;
                switch (cc = bits)
                {
                    case 0:
                        bits = 0; maxpower = (int)Math.Pow(2, 8); power = 1;
                        while (power != maxpower)
                        {
                            resb = data.Val & data.Position;
                            data.Position >>= 1;
                            if (data.Position == 0) { data.Position = resetValue; data.Val = getNextValue(data.Index++); }
                            bits |= (resb > 0 ? 1 : 0) * power;
                            power <<= 1;
                        }
                        dictionary[dictSize++] = ((char)bits).ToString();
                        cc = dictSize - 1;
                        enlargeIn--;
                        break;
                    case 1:
                        bits = 0; maxpower = (int)Math.Pow(2, 16); power = 1;
                        while (power != maxpower)
                        {
                            resb = data.Val & data.Position;
                            data.Position >>= 1;
                            if (data.Position == 0) { data.Position = resetValue; data.Val = getNextValue(data.Index++); }
                            bits |= (resb > 0 ? 1 : 0) * power;
                            power <<= 1;
                        }
                        dictionary[dictSize++] = ((char)bits).ToString();
                        cc = dictSize - 1;
                        enlargeIn--;
                        break;
                    case 2:
                        return result.ToString();
                }

                if (enlargeIn == 0)
                {
                    enlargeIn = Math.Pow(2, numBits);
                    numBits++;
                }

                if (dictionary.ContainsKey(cc))
                    entry = dictionary[cc];
                else if (cc == dictSize)
                    entry = w + w[0];
                else
                    return null;

                result.Append(entry);
                dictionary[dictSize++] = w + entry[0];
                enlargeIn--;
                w = entry;

                if (enlargeIn == 0)
                {
                    enlargeIn = Math.Pow(2, numBits);
                    numBits++;
                }
            }
        }
    }
}
