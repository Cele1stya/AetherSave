using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using AetherSave.Core;
using AetherSave.Engines;

namespace AetherSave.Core
{
    /// <summary>
    /// Generates authentic sample save files for every supported engine AND runs a full end-to-end
    /// mathematical &amp; Win32 live-memory verification suite via `AetherSave.exe --self-test`.
    /// </summary>
    public static class SelfTestSuite
    {
        private const string RepoEs3Key = "Why would you want to cheat?... :o It's no fun. :') :'D";

        public static void GenerateDemoSamples(string samplesDir)
        {
            Directory.CreateDirectory(samplesDir);

            // 1. Authentic Encrypted + GZip R.E.P.O. Easy Save 3 (.es3) file!
            string repoJson = "{\n" +
                "  \"teamHaulCurrency\": { \"__type\": \"int\", \"value\": 3450 },\n" +
                "  \"runStageLevel\": { \"__type\": \"int\", \"value\": 4 },\n" +
                "  \"playerStats\": {\n" +
                "    \"value\": {\n" +
                "      \"playerHealth\": 100,\n" +
                "      \"maxStamina\": 120,\n" +
                "      \"strengthUpgrade\": 2,\n" +
                "      \"speedUpgrade\": 1,\n" +
                "      \"grabRangeUpgrade\": 1,\n" +
                "      \"extraLives\": 1\n" +
                "    }\n" +
                "  }\n" +
                "}";
            byte[] encryptedRepo = UniversalSaveEngine.EncryptEs3(repoJson, RepoEs3Key, true);
            File.WriteAllBytes(Path.Combine(samplesDir, "REPO_SAVE_DemoRun.es3"), encryptedRepo);

            // 2. Authentic Unreal Engine 5 GVAS (.sav) binary save file!
            byte[] gvasBytes = BuildSyntheticUnrealGvas(2500, 150.5f, false);
            File.WriteAllBytes(Path.Combine(samplesDir, "Unreal5_PlayerSave.sav"), gvasBytes);

            // 3. Authentic RPG Maker MV (.rpgsave) LZ-String Base64 save file!
            string rpgJson = "{\"party\":{\"_gold\":1850,\"_steps\":412},\"actors\":{\"_data\":[null,{\"_name\":\"Lyriel\",\"_level\":14,\"_hp\":620,\"_mp\":180,\"_exp\":4300}]}}";
            string rpgLz = LzString.CompressToBase64(rpgJson);
            File.WriteAllText(Path.Combine(samplesDir, "RPGMakerMV_file1.rpgsave"), rpgLz, new UTF8Encoding(false));

            // 4. Binary Offset Schema Demo (.bin) matching profiles/05_binary_demo.json
            byte[] binSave = new byte[64];
            Encoding.ASCII.GetBytes("AETH").CopyTo(binSave, 0);
            BitConverter.GetBytes((int)12500).CopyTo(binSave, 0x08);  // Regiment Funds
            BitConverter.GetBytes((int)45).CopyTo(binSave, 0x0C);     // Wings of Freedom
            BitConverter.GetBytes((float)100.0f).CopyTo(binSave, 0x10); // Gas Pressure
            BitConverter.GetBytes((int)8).CopyTo(binSave, 0x14);      // Blade Stock
            File.WriteAllBytes(Path.Combine(samplesDir, "aot2_binary_schema_demo.bin"), binSave);
        }

        public static int RunAllTests(string baseDir)
        {
            Console.WriteLine("============================================================");
            Console.WriteLine("  AETHERSAVE ENGINE — AUTOMATED VERIFICATION SUITE (x64)");
            Console.WriteLine("============================================================");

            string tempDir = Path.Combine(baseDir, "dist", "_selftest_tmp");
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            Directory.CreateDirectory(tempDir);

            string profilesDir = Path.Combine(baseDir, "profiles");
            List<GameProfile> profiles = ProfileManager.LoadProfiles(profilesDir);
            UniversalSaveEngine saveEngine = new UniversalSaveEngine(profiles);
            TimeMachineEngine timeMachine = new TimeMachineEngine(Path.Combine(tempDir, "vault"));

            int passed = 0;
            int failed = 0;

            // TEST 1: R.E.P.O. Encrypted + GZip Easy Save 3 (.es3) Round-Trip
            try
            {
                GenerateDemoSamples(tempDir);
                string es3Path = Path.Combine(tempDir, "REPO_SAVE_DemoRun.es3");
                SaveDocument doc = saveEngine.LoadSaveFile(es3Path, "", "repo");
                Assert(doc.FormatId == "unity-es3" && doc.WasEncrypted && doc.WasCompressed, "ES3 encryption/gzip flags mismatch");

                SaveField haulField = FindFieldContaining(doc, "teamHaulCurrency");
                Assert(haulField != null && haulField.Value == "3450", "Expected initial haul 3450");

                Dictionary<string, string> edits = new Dictionary<string, string>();
                edits[haulField.Id] = "999999";
                saveEngine.ApplyEditsAndSave(doc.DocumentId, edits, es3Path);

                SaveDocument reloaded = saveEngine.LoadSaveFile(es3Path, "", "");
                SaveField haulAfter = FindFieldContaining(reloaded, "teamHaulCurrency");
                Assert(reloaded.WasEncrypted && haulAfter != null && haulAfter.Value == "999999", "ES3 re-encryption round-trip failed");
                Console.WriteLine("[PASS] Test 1: Unity Easy Save 3 (R.E.P.O. AES-128 + GZip) Decrypt -> Edit -> Re-Encrypt");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 1 (Unity ES3): " + ex.Message);
                failed++;
            }

            // TEST 2: Unreal Engine 4/5 GVAS (.sav) Surgical Binary Patching
            try
            {
                string savPath = Path.Combine(tempDir, "Unreal5_PlayerSave.sav");
                SaveDocument doc = saveEngine.LoadSaveFile(savPath, "", "");
                Assert(doc.FormatId == "unreal-gvas", "Expected unreal-gvas format");

                SaveField goldField = FindFieldContaining(doc, "PlayerGold");
                SaveField hpField = FindFieldContaining(doc, "MaxHealth");
                SaveField godField = FindFieldContaining(doc, "GodMode");
                Assert(goldField != null && goldField.Value == "2500", "GVAS IntProperty parse failed");
                Assert(hpField != null && hpField.Value.StartsWith("150.5"), "GVAS FloatProperty parse failed");
                Assert(godField != null && godField.Value == "false", "GVAS BoolProperty parse failed");

                Dictionary<string, string> edits = new Dictionary<string, string>();
                edits[goldField.Id] = "777777";
                edits[hpField.Id] = "9999.25";
                edits[godField.Id] = "true";
                saveEngine.ApplyEditsAndSave(doc.DocumentId, edits, savPath);

                SaveDocument reloaded = saveEngine.LoadSaveFile(savPath, "", "");
                Assert(FindFieldContaining(reloaded, "PlayerGold").Value == "777777", "GVAS IntProperty patch failed");
                Assert(FindFieldContaining(reloaded, "MaxHealth").Value.StartsWith("9999.25"), "GVAS FloatProperty patch failed");
                Assert(FindFieldContaining(reloaded, "GodMode").Value == "true", "GVAS BoolProperty patch failed");
                Console.WriteLine("[PASS] Test 2: Unreal Engine 4/5 (GVAS .sav) Binary Property Parse & In-Place Patch");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 2 (Unreal GVAS): " + ex.Message);
                failed++;
            }

            // TEST 3: RPG Maker MV (.rpgsave) LZ-String Base64 Round-Trip
            try
            {
                string rpgPath = Path.Combine(tempDir, "RPGMakerMV_file1.rpgsave");
                SaveDocument doc = saveEngine.LoadSaveFile(rpgPath, "", "");
                Assert(doc.FormatId == "rpgmaker-mv", "Expected rpgmaker-mv format");
                SaveField gold = FindFieldContaining(doc, "_gold");
                Assert(gold != null && gold.Value == "1850", "RPG Maker gold parse failed");

                Dictionary<string, string> edits = new Dictionary<string, string>();
                edits[gold.Id] = "888888";
                saveEngine.ApplyEditsAndSave(doc.DocumentId, edits, rpgPath);

                SaveDocument reloaded = saveEngine.LoadSaveFile(rpgPath, "", "");
                Assert(FindFieldContaining(reloaded, "_gold").Value == "888888", "RPG Maker LZ-String round-trip failed");
                Console.WriteLine("[PASS] Test 3: RPG Maker MV (.rpgsave LZ-String Base64) Decompress -> Edit -> Compress");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 3 (RPG Maker MV): " + ex.Message);
                failed++;
            }

            // TEST 4: Win64 Live Process Memory Scanner & Patcher (First Scan -> Next Scan -> WriteProcessMemory)
            IntPtr unmanagedSlot = Marshal.AllocHGlobal(64);
            try
            {
                // Allocate a real native memory block in current process with a unique magic value
                int initialSecret = 135792468;
                int mutatedSecret = 246813579;
                int cheatedSecret = 999999999;
                Marshal.WriteInt32(unmanagedSlot, 0, initialSecret);

                using (MemoryTrainerEngine trainer = new MemoryTrainerEngine(profiles, false))
                {
                    int myPid = Process.GetCurrentProcess().Id;
                    int hits1;
                    trainer.FirstScan(myPid, "int32", initialSecret.ToString(), out hits1);
                    Assert(hits1 >= 1, "FirstScan failed to locate live unmanaged memory address");

                    // Mutate memory live (simulating spending gold in-game)
                    Marshal.WriteInt32(unmanagedSlot, 0, mutatedSecret);

                    int hits2;
                    List<MemoryScanHit> narrowed = trainer.NextScan("exact", mutatedSecret.ToString(), out hits2);
                    Assert(hits2 >= 1, "NextScan failed to narrow down mutated live address");

                    long targetAddr = unmanagedSlot.ToInt64();
                    bool foundExactPtr = false;
                    for (int i = 0; i < narrowed.Count; i++)
                    {
                        if (narrowed[i].Address == targetAddr) { foundExactPtr = true; break; }
                    }
                    Assert(foundExactPtr, "Exact unmanaged pointer was not present in narrowed scan results");

                    bool wrote = trainer.WriteMemoryValue(myPid, targetAddr, "int32", cheatedSecret.ToString());
                    int actualAfterWrite = Marshal.ReadInt32(unmanagedSlot, 0);
                    Assert(wrote && actualAfterWrite == cheatedSecret, "WriteProcessMemory failed to mutate live RAM");
                }
                Console.WriteLine("[PASS] Test 4: Win64 Live Memory Trainer (VirtualQueryEx -> FirstScan -> NextScan -> WriteProcessMemory)");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 4 (Win64 Memory Trainer): " + ex.Message);
                failed++;
            }
            finally
            {
                Marshal.FreeHGlobal(unmanagedSlot);
            }

            // TEST 5: Time-Machine Directory ZIP Snapshot & Rewind Restore
            try
            {
                string gameSaveFolder = Path.Combine(tempDir, "mock_game_saves");
                Directory.CreateDirectory(gameSaveFolder);
                string slotFile = Path.Combine(gameSaveFolder, "run_state.json");
                File.WriteAllText(slotFile, "{\"alive\":true,\"floor\":7}");

                BackupSnapshotInfo snap = timeMachine.CreateSnapshot(gameSaveFolder, "Before Boss Fight");
                Assert(File.Exists(snap.BackupFilePath) && snap.IsDirectoryZip, "Snapshot zip not created");

                // Simulate permadeath wiping save!
                File.WriteAllText(slotFile, "{\"alive\":false,\"floor\":0}");
                timeMachine.RestoreSnapshot(snap.Id);

                string restoredContent = File.ReadAllText(slotFile);
                Assert(restoredContent.Contains("\"alive\":true"), "Time-Machine failed to restore permadeath folder state");
                Console.WriteLine("[PASS] Test 5: Time-Machine Folder Snapshot & Permadeath Rewind (SHA-256: " + snap.Sha256Short + ")");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 5 (Time-Machine): " + ex.Message);
                failed++;
            }

            // TEST 6: Multi-Engine Gallery & CG Unlocker (Ren'Py + RPG Maker MV Global/Recollection)
            try
            {
                GalleryUnlockerEngine galEngine = new GalleryUnlockerEngine(timeMachine);

                // 6A: Mock Ren'Py folder
                string renpyMock = Path.Combine(tempDir, "MockRenpyVN");
                Directory.CreateDirectory(Path.Combine(renpyMock, "game"));
                File.WriteAllBytes(Path.Combine(renpyMock, "game", "archive.rpa"), new byte[] { 0x52, 0x50, 0x41 });

                Dictionary<string, object> renpyInfo = galEngine.InspectGameFolder(renpyMock);
                Assert(Convert.ToString(renpyInfo["engineId"]) == "renpy", "Failed to detect Ren'Py game structure");
                galEngine.ExecuteFolderUnlock(renpyMock, false);
                Assert(File.Exists(Path.Combine(renpyMock, "game", "zz_aethersave_gallery_unlock.rpy")), "Ren'Py unlocker .rpy not installed");
                galEngine.ExecuteFolderUnlock(renpyMock, true);
                Assert(!File.Exists(Path.Combine(renpyMock, "game", "zz_aethersave_gallery_unlock.rpy")), "Ren'Py unlocker .rpy not removed cleanly");

                // 6B: Mock RPG Maker MV folder with global.rpgsave & System.json
                string mvMock = Path.Combine(tempDir, "MockRpgMakerMV");
                Directory.CreateDirectory(Path.Combine(mvMock, "www", "data"));
                Directory.CreateDirectory(Path.Combine(mvMock, "www", "save"));
                File.WriteAllText(Path.Combine(mvMock, "www", "data", "System.json"), "{\"switches\":[\"\",\"SW1\",\"CG1\",\"CG2\",\"CG3\"]}");
                File.WriteAllText(Path.Combine(mvMock, "www", "save", "global.rpgsave"), LzString.CompressToBase64("{\"cg_01\":false,\"gallery_room\":false}"));
                File.WriteAllText(Path.Combine(mvMock, "www", "save", "file1.rpgsave"), LzString.CompressToBase64("{\"switches\":{\"_data\":[null,false,false]}}"));

                galEngine.ExecuteFolderUnlock(mvMock, false);
                string decGlobal = LzString.DecompressFromBase64(File.ReadAllText(Path.Combine(mvMock, "www", "save", "global.rpgsave")));
                string decSlot = LzString.DecompressFromBase64(File.ReadAllText(Path.Combine(mvMock, "www", "save", "file1.rpgsave")));
                Assert(decGlobal.Contains("\"cg_01\":true") && decGlobal.Contains("\"gallery_room\":true"), "RPG Maker global gallery flags not unlocked");
                Assert(!decSlot.Contains("false"), "RPG Maker recollection switches not unlocked");

                Console.WriteLine("[PASS] Test 6: Multi-Engine Gallery & CG Unlocker (Ren'Py Script + RPG Maker Global/Switches)");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 6 (Gallery Unlocker): " + ex.Message);
                failed++;
            }

            timeMachine.Dispose();
            try { Directory.Delete(tempDir, true); } catch { }

            Console.WriteLine("------------------------------------------------------------");
            Console.WriteLine(string.Format("  SUMMARY: {0} PASSED, {1} FAILED", passed, failed));
            Console.WriteLine("============================================================");
            return failed == 0 ? 0 : 1;
        }

        private static SaveField FindFieldContaining(SaveDocument doc, string sub)
        {
            for (int i = 0; i < doc.Fields.Count; i++)
            {
                if (doc.Fields[i].Path.IndexOf(sub, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    doc.Fields[i].Label.IndexOf(sub, StringComparison.OrdinalIgnoreCase) >= 0)
                    return doc.Fields[i];
            }
            return null;
        }

        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception(msg);
        }

        private static byte[] BuildSyntheticUnrealGvas(int gold, float maxHp, bool godMode)
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                // GVAS magic + mock UE header padding
                bw.Write(Encoding.ASCII.GetBytes("GVAS"));
                bw.Write((int)2); // SaveGameFileVersion
                bw.Write((int)522); // PackageFileUEVersion
                bw.Write((int)0);

                // IntProperty: PlayerGold
                WriteUeFString(bw, "PlayerGold");
                WriteUeFString(bw, "IntProperty");
                bw.Write((long)4);
                bw.Write((byte)0); // no guid
                bw.Write(gold);

                // FloatProperty: MaxHealth
                WriteUeFString(bw, "MaxHealth");
                WriteUeFString(bw, "FloatProperty");
                bw.Write((long)4);
                bw.Write((byte)0);
                bw.Write(maxHp);

                // BoolProperty: GodMode
                WriteUeFString(bw, "GodMode");
                WriteUeFString(bw, "BoolProperty");
                bw.Write((long)0);
                bw.Write(godMode ? (byte)1 : (byte)0);
                bw.Write((byte)0);

                WriteUeFString(bw, "None");
                bw.Write((int)0);
                return ms.ToArray();
            }
        }

        private static void WriteUeFString(BinaryWriter bw, string s)
        {
            byte[] ascii = Encoding.ASCII.GetBytes(s);
            bw.Write(ascii.Length + 1);
            bw.Write(ascii);
            bw.Write((byte)0);
        }
    }
}
