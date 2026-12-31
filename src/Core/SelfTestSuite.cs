using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using AetherSave.Core;
using AetherSave.Engines;
using AetherSave.Server;

namespace AetherSave.Core
{
    /// <summary>
    /// Generates authentic sample save files for every supported engine AND runs a full 10-suite end-to-end
    /// mathematical, binary-codec, &amp; Win32 live-memory verification suite via `AetherSave.exe --self-test`.
    /// </summary>
    public static class SelfTestSuite
    {
        private const string RepoEs3Key = "Why would you want to cheat?... :o It's no fun. :') :'D";

        public static void GenerateDemoSamples(string samplesDir)
        {
            Directory.CreateDirectory(samplesDir);

            // 1. Authentic Encrypted + GZip R.E.P.O. Easy Save 3 (.es3) file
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

            // 2. Authentic Unreal Engine 5 PlZ Double-Zlib Compressed GVAS (.sav) with StructProperty + StrProperty!
            byte[] gvasRaw = BuildSyntheticUnrealGvasWithStruct("Rookie", 2500, 150.5f, false);
            byte[] z1 = MultiEngineCodecs.CompressZlib(gvasRaw);
            byte[] z2 = MultiEngineCodecs.CompressZlib(z1);
            byte[] plzSave = new byte[12 + z2.Length];
            Array.Copy(BitConverter.GetBytes(gvasRaw.Length), 0, plzSave, 0, 4);
            Array.Copy(BitConverter.GetBytes(z2.Length), 0, plzSave, 4, 4);
            plzSave[8] = (byte)'P'; plzSave[9] = (byte)'l'; plzSave[10] = (byte)'Z'; plzSave[11] = 0x32;
            Array.Copy(z2, 0, plzSave, 12, z2.Length);
            File.WriteAllBytes(Path.Combine(samplesDir, "Unreal5_PlZ_Compressed.sav"), plzSave);

            // 3. Authentic RPG Maker MV (.rpgsave) LZ-String Base64 save file
            string rpgJson = "{\"party\":{\"_gold\":1850,\"_steps\":412},\"actors\":{\"_data\":[null,{\"_name\":\"Lyriel\",\"_level\":14,\"_hp\":620,\"_mp\":180,\"_exp\":4300}]}}";
            string rpgLz = LzString.CompressToBase64(rpgJson);
            File.WriteAllText(Path.Combine(samplesDir, "RPGMakerMV_file1.rpgsave"), rpgLz, new UTF8Encoding(false));

            // 4. Authentic RPG Maker VX Ace (.rvdata2) Multi-Stream Ruby Marshal 4.8 save file
            File.WriteAllBytes(Path.Combine(samplesDir, "RPGMakerVXAce_Save01.rvdata2"), BuildSyntheticRubyMarshalSave(50, "Aluxes", 12));

            // 5. Authentic Ren'Py (.save) ZIP with Protocol 4 Framed Pickle `log`
            File.WriteAllBytes(Path.Combine(samplesDir, "RenPy_1-1-LT1.save"), BuildSyntheticRenpySaveZip(25, 12.5, false, "Sakura"));

            // 6. Authentic Godot 4 Binary Save (`FileAccess.store_var`)
            File.WriteAllBytes(Path.Combine(samplesDir, "Godot4_user.save"), BuildSyntheticGodot4StoreVar(420, 85.5f, false, "Knight"));

            // 7. Authentic NaniNovel (.nson) Zlib-Compressed JSON save
            byte[] naniZlib = MultiEngineCodecs.CompressZlib(Encoding.UTF8.GetBytes("{\"playerMoney\":300,\"chapterLevel\":2,\"vipRoute\":false}"));
            File.WriteAllBytes(Path.Combine(samplesDir, "NaniNovel_SaveSlot1.nson"), naniZlib);
        }

        public static int RunAllTests(string baseDir)
        {
            Console.WriteLine("============================================================");
            Console.WriteLine("  AETHERSAVE v1.3.1 - 11-ENGINE & SECURITY VERIFICATION SUITE (win-x64)");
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

            GenerateDemoSamples(tempDir);

            // TEST 1: R.E.P.O. Encrypted + GZip Easy Save 3 (.es3) Round-Trip + Atomic Re-Parse
            try
            {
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
                Console.WriteLine("[PASS] Test 1: Unity Easy Save 3 (AES-128 + GZip + Atomic Re-Parse)");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 1 (Unity ES3): " + ex.Message);
                failed++;
            }

            // TEST 2: Unreal Engine 5 PlZ Double-Zlib Compressed GVAS (.sav) + Variable-Length StrProperty inside StructProperty!
            try
            {
                string savPath = Path.Combine(tempDir, "Unreal5_PlZ_Compressed.sav");
                SaveDocument doc = saveEngine.LoadSaveFile(savPath, "", "");
                Assert(doc.FormatId == "unreal-gvas" && doc.SubContainer == "plz2", "Expected PlZ double-zlib unreal-gvas");

                SaveField nameField = FindFieldContaining(doc, "PlayerTitle");
                SaveField goldField = FindFieldContaining(doc, "PlayerGold");
                SaveField hpField = FindFieldContaining(doc, "MaxHealth");
                SaveField godField = FindFieldContaining(doc, "GodMode");
                Assert(nameField != null && nameField.Value == "Rookie", "GVAS StrProperty parse failed");
                Assert(goldField != null && goldField.Value == "2500", "GVAS IntProperty parse failed");

                Dictionary<string, string> edits = new Dictionary<string, string>();
                edits[nameField.Id] = "Supreme Commander AetherSave"; // Longer string inside StructProperty!
                edits[goldField.Id] = "777777";
                edits[hpField.Id] = "9999.25";
                edits[godField.Id] = "true";
                saveEngine.ApplyEditsAndSave(doc.DocumentId, edits, savPath);

                SaveDocument reloaded = saveEngine.LoadSaveFile(savPath, "", "");
                Assert(reloaded.SubContainer == "plz2", "PlZ container lost on repack");
                Assert(FindFieldContaining(reloaded, "PlayerTitle").Value == "Supreme Commander AetherSave", "GVAS StrProperty resize failed");
                Assert(FindFieldContaining(reloaded, "PlayerGold").Value == "777777", "GVAS IntProperty patch failed");
                Assert(FindFieldContaining(reloaded, "MaxHealth").Value.StartsWith("9999.25"), "GVAS FloatProperty patch failed");
                Assert(FindFieldContaining(reloaded, "GodMode").Value == "true", "GVAS BoolProperty patch failed");
                Console.WriteLine("[PASS] Test 2: Unreal Engine 4/5 (PlZ Double-Zlib GVAS + Struct StrProperty Resize)");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 2 (Unreal PlZ GVAS): " + ex.Message);
                failed++;
            }

            // TEST 3: RPG Maker MV (.rpgsave) LZ-String Base64 Round-Trip
            try
            {
                string rpgPath = Path.Combine(tempDir, "RPGMakerMV_file1.rpgsave");
                SaveDocument doc = saveEngine.LoadSaveFile(rpgPath, "", "");
                Assert(doc.FormatId == "rpgmaker-mv", "Expected rpgmaker-mv format");
                SaveField gold = FindFieldContaining(doc, "_gold");
                Assert(gold != null && gold.Value == "1850", "RPG Maker MV gold parse failed");

                Dictionary<string, string> edits = new Dictionary<string, string>();
                edits[gold.Id] = "888888";
                saveEngine.ApplyEditsAndSave(doc.DocumentId, edits, rpgPath);

                SaveDocument reloaded = saveEngine.LoadSaveFile(rpgPath, "", "");
                Assert(FindFieldContaining(reloaded, "_gold").Value == "888888", "RPG Maker MV round-trip failed");
                Console.WriteLine("[PASS] Test 3: RPG Maker MV/MZ (.rpgsave LZ-String Base64)");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 3 (RPG Maker MV): " + ex.Message);
                failed++;
            }

            // TEST 4: RPG Maker VX Ace / XP / VX (.rvdata2 Multi-Stream Ruby Marshal 4.8)
            try
            {
                string rvPath = Path.Combine(tempDir, "RPGMakerVXAce_Save01.rvdata2");
                SaveDocument doc = saveEngine.LoadSaveFile(rvPath, "", "");
                Assert(doc.FormatId == "rpgmaker-marshal", "Expected rpgmaker-marshal format");

                SaveField goldField = FindFieldContaining(doc, "gold");
                SaveField heroField = FindFieldContaining(doc, "name");
                SaveField lvlField = FindFieldContaining(doc, "level");
                Assert(goldField != null && goldField.Value == "50", "Ruby Marshal Fixnum parse failed");
                Assert(heroField != null && heroField.Value == "Aluxes", "Ruby Marshal InstVar String parse failed");

                Dictionary<string, string> edits = new Dictionary<string, string>();
                edits[goldField.Id] = "999999"; // Expands 1-byte Ruby Fixnum (50+5) into 3-byte LE Fixnum!
                edits[heroField.Id] = "AetherHero";
                edits[lvlField.Id] = "99";
                saveEngine.ApplyEditsAndSave(doc.DocumentId, edits, rvPath);

                SaveDocument reloaded = saveEngine.LoadSaveFile(rvPath, "", "");
                Assert(FindFieldContaining(reloaded, "gold").Value == "999999", "Ruby Marshal Fixnum resize failed");
                Assert(FindFieldContaining(reloaded, "name").Value == "AetherHero", "Ruby Marshal String resize failed");
                Assert(FindFieldContaining(reloaded, "level").Value == "99", "Ruby Marshal second stream edit failed");
                Console.WriteLine("[PASS] Test 4: RPG Maker XP/VX/VX Ace (.rvdata2 Multi-Stream Ruby Marshal 4.8)");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 4 (Ruby Marshal): " + ex.Message);
                failed++;
            }

            // TEST 5: Ren'Py Visual Novel (.save ZIP + Framed Python Pickle Protocol 4)
            try
            {
                string rpySavePath = Path.Combine(tempDir, "RenPy_1-1-LT1.save");
                SaveDocument doc = saveEngine.LoadSaveFile(rpySavePath, "", "");
                Assert(doc.FormatId == "renpy-save", "Expected renpy-save format");

                SaveField moneyF = FindFieldContaining(doc, "player_money");
                SaveField affF = FindFieldContaining(doc, "affection_points");
                SaveField vipF = FindFieldContaining(doc, "secret_ending_unlocked");
                Assert(moneyF != null && moneyF.Value == "25", "Ren'Py Pickle BININT1 parse failed");
                Assert(affF != null && affF.Value.StartsWith("12.5"), "Ren'Py Pickle BINFLOAT parse failed");
                Assert(vipF != null && vipF.Value == "false", "Ren'Py Pickle NEWFALSE parse failed");

                Dictionary<string, string> edits = new Dictionary<string, string>();
                edits[moneyF.Id] = "500000"; // Promotes BININT1 ('K') -> BININT ('J') & recalculates FRAME length!
                edits[affF.Id] = "999.75";
                edits[vipF.Id] = "true";
                saveEngine.ApplyEditsAndSave(doc.DocumentId, edits, rpySavePath);

                SaveDocument reloaded = saveEngine.LoadSaveFile(rpySavePath, "", "");
                Assert(FindFieldContaining(reloaded, "player_money").Value == "500000", "Ren'Py Pickle int promotion failed");
                Assert(FindFieldContaining(reloaded, "affection_points").Value.StartsWith("999.75"), "Ren'Py Pickle float patch failed");
                Assert(FindFieldContaining(reloaded, "secret_ending_unlocked").Value == "true", "Ren'Py Pickle bool patch failed");
                Console.WriteLine("[PASS] Test 5: Ren'Py Visual Novel (.save ZIP + Framed Python Pickle Variables)");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 5 (Ren'Py .save): " + ex.Message);
                failed++;
            }

            // TEST 6: Godot Engine 4 Binary Save (`FileAccess.store_var`)
            try
            {
                string gdPath = Path.Combine(tempDir, "Godot4_user.save");
                SaveDocument doc = saveEngine.LoadSaveFile(gdPath, "", "");
                Assert(doc.FormatId == "godot-binary", "Expected godot-binary format");

                SaveField coinsF = FindFieldContaining(doc, "gold_coins");
                SaveField hpF = FindFieldContaining(doc, "player_hp");
                SaveField titleF = FindFieldContaining(doc, "hero_class");
                Assert(coinsF != null && coinsF.Value == "420", "Godot store_var int parse failed");
                Assert(titleF != null && titleF.Value == "Knight", "Godot store_var string parse failed");

                Dictionary<string, string> edits = new Dictionary<string, string>();
                edits[coinsF.Id] = "999999";
                edits[hpF.Id] = "500.5";
                edits[titleF.Id] = "PaladinGrandmaster"; // Tests 4-byte alignment padding recalculation!
                saveEngine.ApplyEditsAndSave(doc.DocumentId, edits, gdPath);

                SaveDocument reloaded = saveEngine.LoadSaveFile(gdPath, "", "");
                Assert(FindFieldContaining(reloaded, "gold_coins").Value == "999999", "Godot store_var int patch failed");
                Assert(FindFieldContaining(reloaded, "hero_class").Value == "PaladinGrandmaster", "Godot store_var 4-byte string alignment failed");
                Console.WriteLine("[PASS] Test 6: Godot Engine 3/4 Binary Variant (FileAccess.store_var)");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 6 (Godot Binary): " + ex.Message);
                failed++;
            }

            // TEST 7: NaniNovel / Zlib-Compressed JSON (.nson RFC 1950 + Adler-32)
            try
            {
                string nsonPath = Path.Combine(tempDir, "NaniNovel_SaveSlot1.nson");
                SaveDocument doc = saveEngine.LoadSaveFile(nsonPath, "", "");
                Assert(doc.FormatId == "zlib-json", "Expected zlib-json format");

                SaveField moneyF = FindFieldContaining(doc, "playerMoney");
                Assert(moneyF != null && moneyF.Value == "300", "Zlib JSON parse failed");

                Dictionary<string, string> edits = new Dictionary<string, string>();
                edits[moneyF.Id] = "750000";
                saveEngine.ApplyEditsAndSave(doc.DocumentId, edits, nsonPath);

                SaveDocument reloaded = saveEngine.LoadSaveFile(nsonPath, "", "");
                Assert(reloaded.FormatId == "zlib-json" && FindFieldContaining(reloaded, "playerMoney").Value == "750000", "Zlib Adler-32 round-trip failed");
                Console.WriteLine("[PASS] Test 7: NaniNovel / Zlib-Compressed JSON (.nson RFC 1950 + Adler-32)");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 7 (Zlib JSON): " + ex.Message);
                failed++;
            }

            // TEST 8: Win64 Live Process Memory Trainer (Exact + Bar Range Scan + Free Saved Cheat Presets)
            IntPtr unmanagedSlot = Marshal.AllocHGlobal(64);
            try
            {
                int initialSecret = 135792468;
                int mutatedSecret = 246813579;
                int cheatedSecret = 999999999;
                Marshal.WriteInt32(unmanagedSlot, 0, initialSecret);
                Marshal.WriteInt32(unmanagedSlot, 16, BitConverter.ToInt32(BitConverter.GetBytes(87.5f), 0)); // Simulated visual HP bar!

                using (MemoryTrainerEngine trainer = new MemoryTrainerEngine(profiles, false, Path.Combine(tempDir, "vault")))
                {
                    int myPid = Process.GetCurrentProcess().Id;
                    int hits1;
                    trainer.FirstScan(myPid, "int32", initialSecret.ToString(), out hits1, "exact");
                    Assert(hits1 >= 1, "FirstScan exact failed");

                    Marshal.WriteInt32(unmanagedSlot, 0, mutatedSecret);
                    int hits2;
                    List<MemoryScanHit> narrowed = trainer.NextScan("exact", mutatedSecret.ToString(), out hits2);
                    Assert(hits2 >= 1, "NextScan exact failed");

                    long targetAddr = unmanagedSlot.ToInt64();
                    bool wrote = trainer.WriteMemoryValue(myPid, targetAddr, "int32", cheatedSecret.ToString());
                    Assert(wrote && Marshal.ReadInt32(unmanagedSlot, 0) == cheatedSecret, "WriteProcessMemory failed");

                    // Test Health-Bar Range Scan ("80..90" -> damage to 42.25f -> Decreased NextScan!)
                    int barHits1;
                    trainer.FirstScan(myPid, "float", "87..88", out barHits1, "bar");
                    Assert(barHits1 >= 1, "Health-Bar Range FirstScan failed");
                    Marshal.WriteInt32(unmanagedSlot, 16, BitConverter.ToInt32(BitConverter.GetBytes(42.25f), 0));
                    int barHits2;
                    trainer.NextScan("decreased", "", out barHits2);
                    Assert(barHits2 >= 1, "Health-Bar Decreased NextScan failed");

                    // Test Free Saved Cheat Presets persistence
                    string myProcName = Process.GetCurrentProcess().ProcessName;
                    trainer.AddOrUpdateCheat(myPid, "Infinite Gold", targetAddr, "int32", "999999", false, "F1");
                    int savedCnt = trainer.SaveCheatsPreset(myProcName);
                    Assert(savedCnt == 1, "SaveCheatsPreset failed");
                }
                Console.WriteLine("[PASS] Test 8: Win64 Live Memory Trainer (Exact + Health-Bar Range + Saved Mods)");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 8 (Win64 Memory Trainer): " + ex.Message);
                failed++;
            }
            finally
            {
                Marshal.FreeHGlobal(unmanagedSlot);
            }

            // TEST 9: Time-Machine Directory ZIP Snapshot & Rewind Restore
            try
            {
                string gameSaveFolder = Path.Combine(tempDir, "mock_game_saves");
                Directory.CreateDirectory(gameSaveFolder);
                string slotFile = Path.Combine(gameSaveFolder, "run_state.json");
                File.WriteAllText(slotFile, "{\"alive\":true,\"floor\":7}");

                BackupSnapshotInfo snap = timeMachine.CreateSnapshot(gameSaveFolder, "Before Boss Fight");
                Assert(File.Exists(snap.BackupFilePath) && snap.IsDirectoryZip, "Snapshot zip not created");

                File.WriteAllText(slotFile, "{\"alive\":false,\"floor\":0}");
                timeMachine.RestoreSnapshot(snap.Id);

                string restoredContent = File.ReadAllText(slotFile);
                Assert(restoredContent.Contains("\"alive\":true"), "Time-Machine failed to restore permadeath folder state");
                Console.WriteLine("[PASS] Test 9: Time-Machine Folder Snapshot & Permadeath Rewind (SHA-256: " + snap.Sha256Short + ")");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 9 (Time-Machine): " + ex.Message);
                failed++;
            }

            // TEST 10: Multi-Engine Gallery & CG Unlocker (Ren'Py + RPG Maker MV Global/Recollection)
            try
            {
                GalleryUnlockerEngine galEngine = new GalleryUnlockerEngine(timeMachine);

                string renpyMock = Path.Combine(tempDir, "MockRenpyVN");
                Directory.CreateDirectory(Path.Combine(renpyMock, "game"));
                File.WriteAllBytes(Path.Combine(renpyMock, "game", "archive.rpa"), new byte[] { 0x52, 0x50, 0x41 });

                Dictionary<string, object> renpyInfo = galEngine.InspectGameFolder(renpyMock);
                Assert(Convert.ToString(renpyInfo["engineId"]) == "renpy", "Failed to detect Ren'Py game structure");
                galEngine.ExecuteFolderUnlock(renpyMock, false);
                Assert(File.Exists(Path.Combine(renpyMock, "game", "zz_aethersave_gallery_unlock.rpy")), "Ren'Py unlocker .rpy not installed");
                galEngine.ExecuteFolderUnlock(renpyMock, true);
                Assert(!File.Exists(Path.Combine(renpyMock, "game", "zz_aethersave_gallery_unlock.rpy")), "Ren'Py unlocker .rpy not removed cleanly");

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

                Console.WriteLine("[PASS] Test 10: Multi-Engine Gallery & CG Unlocker (Ren'Py + RPG Maker)");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 10 (Gallery Unlocker): " + ex.Message);
                failed++;
            }

            // TEST 11: Fase 1 Security & Hardening Gate (Loopback Auth, Host/Origin/Size Limits, Safe XML, Registry Guard)
            try
            {
                int testPort = PickFreeLoopbackPort();
                GalleryUnlockerEngine secGalEngine = new GalleryUnlockerEngine(timeMachine, saveEngine);
                using (MemoryTrainerEngine secTrainer = new MemoryTrainerEngine(profiles, false))
                using (AetherServer srv = new AetherServer(
                    testPort,
                    Path.Combine(baseDir, "src", "UI"),
                    Path.Combine(tempDir, "_sec_stg"),
                    profiles,
                    saveEngine,
                    secTrainer,
                    timeMachine,
                    secGalEngine,
                    null))
                {
                    srv.Start();
                    string host = "127.0.0.1:" + testPort;

                    // 11a: GET / injects per-session token into index.html
                    string rHome = SendRawHttp(testPort, "GET / HTTP/1.1\r\nHost: " + host + "\r\nConnection: close\r\n\r\n");
                    Assert(rHome.StartsWith("HTTP/1.1 200"), "GET / expected 200, got: " + FirstLine(rHome));
                    Assert(rHome.Contains("window.__AETHER_TOKEN__=\"" + srv.SessionToken + "\""), "Session token not injected into index.html");

                    // 11b: /api/status without headers -> 403
                    string rNoHdr = SendRawHttp(testPort, "GET /api/status HTTP/1.1\r\nHost: " + host + "\r\nConnection: close\r\n\r\n");
                    Assert(rNoHdr.StartsWith("HTTP/1.1 403"), "Missing auth headers expected 403, got: " + FirstLine(rNoHdr));

                    // 11c: /api/status with wrong token -> 403
                    string rBadTok = SendRawHttp(testPort, "GET /api/status HTTP/1.1\r\nHost: " + host + "\r\nX-Aether: 1\r\nX-Aether-Token: deadbeef\r\nConnection: close\r\n\r\n");
                    Assert(rBadTok.StartsWith("HTTP/1.1 403"), "Wrong token expected 403, got: " + FirstLine(rBadTok));

                    // 11d: /api/status with foreign Host -> 403
                    string rBadHost = SendRawHttp(testPort, "GET /api/status HTTP/1.1\r\nHost: evil.com\r\nX-Aether: 1\r\nX-Aether-Token: " + srv.SessionToken + "\r\nConnection: close\r\n\r\n");
                    Assert(rBadHost.StartsWith("HTTP/1.1 403"), "Foreign Host expected 403, got: " + FirstLine(rBadHost));

                    // 11e: POST /api/status with foreign Origin -> 403
                    string rBadOrigin = SendRawHttp(testPort, "POST /api/status HTTP/1.1\r\nHost: " + host + "\r\nOrigin: https://evil.com\r\nX-Aether: 1\r\nX-Aether-Token: " + srv.SessionToken + "\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}");
                    Assert(rBadOrigin.StartsWith("HTTP/1.1 403"), "Foreign Origin expected 403, got: " + FirstLine(rBadOrigin));

                    // 11f: Negative Content-Length -> 400; Oversized Content-Length (100 MB) -> 413
                    string rNegLen = SendRawHttp(testPort, "POST /api/status HTTP/1.1\r\nHost: " + host + "\r\nX-Aether: 1\r\nX-Aether-Token: " + srv.SessionToken + "\r\nContent-Length: -10\r\nConnection: close\r\n\r\n");
                    Assert(rNegLen.StartsWith("HTTP/1.1 400"), "Negative Content-Length expected 400, got: " + FirstLine(rNegLen));

                    string rHugeLen = SendRawHttp(testPort, "POST /api/status HTTP/1.1\r\nHost: " + host + "\r\nX-Aether: 1\r\nX-Aether-Token: " + srv.SessionToken + "\r\nContent-Length: 100000000\r\nConnection: close\r\n\r\n");
                    Assert(rHugeLen.StartsWith("HTTP/1.1 413"), "Oversized Content-Length expected 413, got: " + FirstLine(rHugeLen));

                    // 11g: Valid request with Host + X-Aether + Session Token -> 200
                    string rOk = SendRawHttp(testPort, "GET /api/status HTTP/1.1\r\nHost: " + host + "\r\nX-Aether: 1\r\nX-Aether-Token: " + srv.SessionToken + "\r\nConnection: close\r\n\r\n");
                    Assert(rOk.StartsWith("HTTP/1.1 200") && rOk.Contains("\"ok\":true"), "Valid API call expected 200 ok:true, got: " + FirstLine(rOk));

                    // 11h: Safe XML loader rejects DTD / XXE payload
                    bool xmlBlocked = false;
                    try
                    {
                        UniversalSaveEngine.LoadSafeXmlDocument("<!DOCTYPE lol [<!ENTITY a \"123\">]><save>&a;</save>");
                    }
                    catch (XmlException)
                    {
                        xmlBlocked = true;
                    }
                    Assert(xmlBlocked, "LoadSafeXmlDocument failed to prohibit DTD/XXE payload");

                    // 11i: Unity Registry unlocker blocks non-Unity registry subkeys
                    bool regBlocked = false;
                    try
                    {
                        secGalEngine.UnlockUnityRegistryFlags("Software\\Microsoft\\Windows", tempDir);
                    }
                    catch (InvalidOperationException)
                    {
                        regBlocked = true;
                    }
                    Assert(regBlocked, "UnlockUnityRegistryFlags failed to block non-Unity registry key");
                }

                Console.WriteLine("[PASS] Test 11: Fase 1 Security Hardening (Host/Origin/Token 403, Size 400/413, Safe XML, Registry Guard)");
                passed++;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Test 11 (Security Hardening): " + ex.Message);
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

        private static int PickFreeLoopbackPort()
        {
            TcpListener tl = new TcpListener(IPAddress.Loopback, 0);
            tl.Start();
            int p = ((IPEndPoint)tl.LocalEndpoint).Port;
            tl.Stop();
            return p;
        }

        private static string SendRawHttp(int port, string rawRequest)
        {
            using (TcpClient client = new TcpClient())
            {
                client.Connect(IPAddress.Loopback, port);
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                NetworkStream ns = client.GetStream();
                byte[] reqBytes = Encoding.ASCII.GetBytes(rawRequest);
                ns.Write(reqBytes, 0, reqBytes.Length);
                ns.Flush();

                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buf = new byte[4096];
                    int r;
                    while ((r = ns.Read(buf, 0, buf.Length)) > 0)
                        ms.Write(buf, 0, r);
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            }
        }

        private static string FirstLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "<empty>";
            int idx = s.IndexOf('\r');
            if (idx < 0) idx = s.IndexOf('\n');
            return idx > 0 ? s.Substring(0, idx) : s;
        }

        private static byte[] BuildSyntheticUnrealGvasWithStruct(string playerTitle, int gold, float maxHp, bool godMode)
        {
            // Build inner StructProperty children buffer first
            byte[] structChildren;
            using (MemoryStream cms = new MemoryStream())
            using (BinaryWriter cbw = new BinaryWriter(cms))
            {
                // StrProperty: PlayerTitle
                WriteUeFString(cbw, "PlayerTitle");
                WriteUeFString(cbw, "StrProperty");
                byte[] strBytes = Encoding.ASCII.GetBytes(playerTitle);
                cbw.Write((long)(4 + strBytes.Length + 1));
                cbw.Write((byte)0);
                cbw.Write(strBytes.Length + 1);
                cbw.Write(strBytes);
                cbw.Write((byte)0);

                // IntProperty: PlayerGold
                WriteUeFString(cbw, "PlayerGold");
                WriteUeFString(cbw, "IntProperty");
                cbw.Write((long)4);
                cbw.Write((byte)0);
                cbw.Write(gold);

                WriteUeFString(cbw, "None");
                structChildren = cms.ToArray();
            }

            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                bw.Write(Encoding.ASCII.GetBytes("GVAS"));
                bw.Write((int)2);
                bw.Write((int)522);
                bw.Write((int)0);

                // Enclosing StructProperty: HeroSaveStruct
                WriteUeFString(bw, "HeroSaveData");
                WriteUeFString(bw, "StructProperty");
                bw.Write((long)structChildren.Length);
                WriteUeFString(bw, "HeroStruct");
                bw.Write(new byte[16]); // Struct GUID
                bw.Write((byte)0);      // hasGuid
                bw.Write(structChildren);

                // Top-level FloatProperty: MaxHealth
                WriteUeFString(bw, "MaxHealth");
                WriteUeFString(bw, "FloatProperty");
                bw.Write((long)4);
                bw.Write((byte)0);
                bw.Write(maxHp);

                // Top-level BoolProperty: GodMode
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

        private static byte[] BuildSyntheticRubyMarshalSave(int gold, string heroName, int heroLevel)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                // Stream 1: Game_Party { @gold = 50, @steps = 120 }
                ms.WriteByte(0x04); ms.WriteByte(0x08);
                ms.WriteByte((byte)'o');
                WriteRubySym(ms, "Game_Party");
                MultiEngineCodecs.WriteRubyLong(ms, 2);
                WriteRubySym(ms, "@gold");
                ms.WriteByte((byte)'i'); MultiEngineCodecs.WriteRubyLong(ms, gold);
                WriteRubySym(ms, "@steps");
                ms.WriteByte((byte)'i'); MultiEngineCodecs.WriteRubyLong(ms, 120);

                // Stream 2: Game_Actor { @name = InstVar("Aluxes", :E => true), @level = 12 }
                ms.WriteByte(0x04); ms.WriteByte(0x08);
                ms.WriteByte((byte)'o');
                WriteRubySym(ms, "Game_Actor");
                MultiEngineCodecs.WriteRubyLong(ms, 2);
                WriteRubySym(ms, "@name");
                ms.WriteByte((byte)'I');
                ms.WriteByte((byte)'"');
                byte[] nb = Encoding.UTF8.GetBytes(heroName);
                MultiEngineCodecs.WriteRubyLong(ms, nb.Length);
                ms.Write(nb, 0, nb.Length);
                MultiEngineCodecs.WriteRubyLong(ms, 1);
                WriteRubySym(ms, "E");
                ms.WriteByte((byte)'T');

                WriteRubySym(ms, "@level");
                ms.WriteByte((byte)'i'); MultiEngineCodecs.WriteRubyLong(ms, heroLevel);
                return ms.ToArray();
            }
        }

        private static void WriteRubySym(Stream s, string sym)
        {
            s.WriteByte((byte)':');
            byte[] b = Encoding.UTF8.GetBytes(sym);
            MultiEngineCodecs.WriteRubyLong(s, b.Length);
            s.Write(b, 0, b.Length);
        }

        private static byte[] BuildSyntheticRenpySaveZip(int money, double affection, bool endingUnlocked, string routeName)
        {
            // Build authentic Python 3 Protocol 4 Framed Pickle representing Ren'Py store dict
            byte[] body;
            using (MemoryStream pms = new MemoryStream())
            {
                pms.WriteByte((byte)'}'); // EMPTY_DICT
                pms.WriteByte(0x94);      // MEMOIZE
                pms.WriteByte((byte)'('); // MARK

                WritePickleShortUnicode(pms, "player_money");
                pms.WriteByte(0x94);
                pms.WriteByte((byte)'K'); pms.WriteByte((byte)money); // BININT1

                WritePickleShortUnicode(pms, "affection_points");
                pms.WriteByte(0x94);
                pms.WriteByte((byte)'G'); // BINFLOAT big-endian
                byte[] flt = BitConverter.GetBytes(affection);
                if (BitConverter.IsLittleEndian) Array.Reverse(flt);
                pms.Write(flt, 0, 8);

                WritePickleShortUnicode(pms, "secret_ending_unlocked");
                pms.WriteByte(0x94);
                pms.WriteByte(endingUnlocked ? (byte)0x88 : (byte)0x89);

                WritePickleShortUnicode(pms, "current_route");
                pms.WriteByte(0x94);
                WritePickleShortUnicode(pms, routeName);
                pms.WriteByte(0x94);

                pms.WriteByte((byte)'u'); // SETITEMS
                pms.WriteByte((byte)'.'); // STOP
                body = pms.ToArray();
            }

            byte[] framedPickle;
            using (MemoryStream fms = new MemoryStream())
            {
                fms.WriteByte(0x80); fms.WriteByte(0x04); // PROTO 4
                fms.WriteByte(0x95);                      // FRAME
                byte[] len8 = BitConverter.GetBytes((ulong)body.Length);
                fms.Write(len8, 0, 8);
                fms.Write(body, 0, body.Length);
                framedPickle = fms.ToArray();
            }

            byte[] compressedLog = MultiEngineCodecs.CompressZlib(framedPickle);

            using (MemoryStream zms = new MemoryStream())
            {
                using (ZipArchive za = new ZipArchive(zms, ZipArchiveMode.Create, true))
                {
                    ZipArchiveEntry eVer = za.CreateEntry("renpy_version");
                    using (Stream s = eVer.Open())
                    {
                        byte[] vb = Encoding.UTF8.GetBytes("Ren'Py 8.2.1");
                        s.Write(vb, 0, vb.Length);
                    }
                    ZipArchiveEntry eLog = za.CreateEntry("log");
                    using (Stream s = eLog.Open())
                    {
                        s.Write(compressedLog, 0, compressedLog.Length);
                    }
                }
                return zms.ToArray();
            }
        }

        private static void WritePickleShortUnicode(Stream s, string str)
        {
            byte[] b = Encoding.UTF8.GetBytes(str);
            s.WriteByte(0x8C);
            s.WriteByte((byte)b.Length);
            s.Write(b, 0, b.Length);
        }

        private static byte[] BuildSyntheticGodot4StoreVar(int coins, float hp, bool hardMode, string heroClass)
        {
            using (MemoryStream pms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(pms))
            {
                bw.Write((uint)27); // Godot 4 Dictionary
                bw.Write((uint)4);  // 4 key-value pairs

                WriteGodotStr(bw, "gold_coins");
                bw.Write((uint)2); bw.Write(coins);

                WriteGodotStr(bw, "player_hp");
                bw.Write((uint)3); bw.Write(hp);

                WriteGodotStr(bw, "hard_mode");
                bw.Write((uint)1); bw.Write(hardMode ? 1 : 0);

                WriteGodotStr(bw, "hero_class");
                WriteGodotStr(bw, heroClass);

                byte[] payload = pms.ToArray();
                byte[] full = new byte[4 + payload.Length];
                Array.Copy(BitConverter.GetBytes((uint)payload.Length), 0, full, 0, 4);
                Array.Copy(payload, 0, full, 4, payload.Length);
                return full;
            }
        }

        private static void WriteGodotStr(BinaryWriter bw, string s)
        {
            bw.Write((uint)4);
            byte[] b = Encoding.UTF8.GetBytes(s);
            bw.Write(b.Length);
            bw.Write(b);
            int pad = (4 - (b.Length % 4)) % 4;
            for (int i = 0; i < pad; i++) bw.Write((byte)0);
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
