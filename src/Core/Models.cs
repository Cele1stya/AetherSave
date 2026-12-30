using System;
using System.Collections.Generic;

namespace AetherSave.Core
{
    public class SaveField
    {
        public string Id;
        public string Path;
        public string Label;
        public string Category;      // Economy, Survival, Progression, Combat, Inventory, General
        public string ValueType;     // int, float, bool, string
        public string Value;
        public long BinaryOffset;    // Used by GVAS & Binary profile adapters (-1 if tree-based)
        public string BinaryType;    // int32, uint32, int16, uint16, int64, float, double, bool, byte
        public bool IsSmartTrainer;
        public long SuggestedMax;
        public long QuickAdd;

        public SaveField()
        {
            Id = "";
            Path = "";
            Label = "";
            Category = "General";
            ValueType = "string";
            Value = "";
            BinaryOffset = -1;
            BinaryType = "";
            IsSmartTrainer = false;
            SuggestedMax = 999999;
            QuickAdd = 1000;
        }
    }

    public class SaveDocument
    {
        public string DocumentId;
        public string FilePath;
        public string FileName;
        public string FormatId;       // unity-es3, unreal-gvas, rpgmaker-mv, rpgmaker-marshal, renpy-save, godot-binary, zlib-json, url-json, json, ini, xml, binary-profile, raw-binary
        public string FormatBadge;
        public string SubContainer;   // "", "zlib", "u32-zlib", "plz1", "plz2"
        public bool WasEncrypted;
        public bool WasCompressed;
        public string EncryptionKeyUsed;
        public string ProfileId;
        public long FileSizeBytes;
        public string LastBackupPath;
        public List<SaveField> Fields;
        public object ParsedRoot;     // Dictionary/List for JSON/INI/ES3/RPGMaker
        public byte[] RawBytes;       // Original bytes for GVAS/Binary patching

        public SaveDocument()
        {
            DocumentId = Guid.NewGuid().ToString("N");
            FilePath = "";
            FileName = "";
            FormatId = "unknown";
            FormatBadge = "Unknown";
            SubContainer = "";
            WasEncrypted = false;
            WasCompressed = false;
            EncryptionKeyUsed = "";
            ProfileId = "";
            FileSizeBytes = 0;
            LastBackupPath = "";
            Fields = new List<SaveField>();
            ParsedRoot = null;
            RawBytes = null;
        }
    }

    public class BinaryFieldSpec
    {
        public string Id;
        public string Label;
        public string Category;
        public long Offset;
        public string DataType;      // int32, uint32, int16, uint16, int64, float, double, byte
        public bool BigEndian;
        public long SuggestedMax;
        public long QuickAdd;

        public BinaryFieldSpec()
        {
            Id = "";
            Label = "";
            Category = "General";
            Offset = 0;
            DataType = "int32";
            BigEndian = false;
            SuggestedMax = 999999;
            QuickAdd = 1000;
        }
    }

    public class TrainerPresetSpec
    {
        public string Id;
        public string Label;
        public string Description;
        public string Category;
        public string Hotkey;        // F1..F8
        public string ValueType;     // int32, float, double, int64
        public string DefaultValue;
        public string AobPattern;    // Optional AOB signature
        public string Hint;

        public TrainerPresetSpec()
        {
            Id = "";
            Label = "";
            Description = "";
            Category = "Survival";
            Hotkey = "F1";
            ValueType = "int32";
            DefaultValue = "999999";
            AobPattern = "";
            Hint = "";
        }
    }

    public class GameProfile
    {
        public string Id;
        public string Title;
        public string Developer;
        public string Engine;
        public string ModeBadge;     // SAVE + LIVE TRAINER, LIVE TRAINER + TIME MACHINE, etc.
        public string AccentColor;
        public string ProcessNames;  // Comma-separated exe names without .exe
        public List<string> SavePaths;
        public string FilePattern;
        public string SaveFormat;    // unity-es3, unreal-gvas, binary-profile, rpgmaker-mv, live-only
        public string Es3Password;
        public string Notes;
        public List<BinaryFieldSpec> BinaryFields;
        public List<TrainerPresetSpec> TrainerPresets;

        public GameProfile()
        {
            Id = "";
            Title = "";
            Developer = "";
            Engine = "";
            ModeBadge = "UNIVERSAL";
            AccentColor = "#00F0FF";
            ProcessNames = "";
            SavePaths = new List<string>();
            FilePattern = "*.*";
            SaveFormat = "auto";
            Es3Password = "";
            Notes = "";
            BinaryFields = new List<BinaryFieldSpec>();
            TrainerPresets = new List<TrainerPresetSpec>();
        }
    }

    public class MemoryProcessInfo
    {
        public int Pid;
        public string Name;
        public string WindowTitle;
        public long MemoryMb;
        public string SafetyStatus;  // SAFE_OFFLINE, BLOCKED_ANTICHEAT, SYSTEM_PROTECTED
        public string SafetyReason;
        public string MatchedProfileId;
    }

    public class MemoryScanHit
    {
        public long Address;
        public string AddressHex;
        public string CurrentValue;
        public string PreviousValue;
        public string ValueType;
    }

    public class ActiveCheatEntry
    {
        public string Id;
        public int Pid;
        public string ProcessName;
        public string Label;
        public long Address;
        public string AddressHex;
        public string ValueType;
        public string TargetValue;
        public bool IsFrozen;
        public string Hotkey;        // F1..F8 or ""

        public ActiveCheatEntry()
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 8);
            Pid = 0;
            ProcessName = "";
            Label = "Custom Cheat";
            Address = 0;
            AddressHex = "0x0";
            ValueType = "int32";
            TargetValue = "999";
            IsFrozen = false;
            Hotkey = "";
        }
    }

    public class SavedCheatPresetFile
    {
        public string GameKey;
        public List<ActiveCheatEntry> Cheats;
    }

    public class BackupSnapshotInfo
    {
        public string Id;
        public string Label;
        public string SourcePath;
        public string BackupFilePath;
        public bool IsDirectoryZip;
        public string CreatedAt;
        public long SizeBytes;
        public string Sha256Short;
    }
}
