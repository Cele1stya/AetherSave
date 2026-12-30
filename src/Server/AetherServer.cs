using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using AetherSave.Core;
using AetherSave.Engines;

namespace AetherSave.Server
{
    /// <summary>
    /// Zero-admin Embedded Loopback HTTP/1.1 Desktop Bridge (127.0.0.1 TcpListener — no http.sys URLACL needed!)
    /// connecting the Glassmorphism UI Window to Native Win64 Memory Trainer, In-Game TopMost HUD Overlay,
    /// Multi-Engine Save Parser, Native Windows File Dialogs, and Time-Machine Vault.
    /// </summary>
    public class AetherServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly int _port;
        private readonly string _uiRoot;
        private readonly string _stagingDir;
        private readonly List<GameProfile> _profiles;
        private readonly UniversalSaveEngine _saveEngine;
        private readonly MemoryTrainerEngine _trainerEngine;
        private readonly TimeMachineEngine _timeMachine;
        private readonly GalleryUnlockerEngine _galleryEngine;
        private readonly InGameOverlayForm _overlayHud;
        private bool _running;
        private Thread _serverThread;
        public Action OnShutdownRequested;

        public int Port { get { return _port; } }

        public AetherServer(
            int port,
            string uiRoot,
            string stagingDir,
            List<GameProfile> profiles,
            UniversalSaveEngine saveEngine,
            MemoryTrainerEngine trainerEngine,
            TimeMachineEngine timeMachine,
            GalleryUnlockerEngine galleryEngine,
            InGameOverlayForm overlayHud = null)
        {
            _port = port;
            _uiRoot = uiRoot;
            _stagingDir = stagingDir;
            Directory.CreateDirectory(_stagingDir);
            _profiles = profiles;
            _saveEngine = saveEngine;
            _trainerEngine = trainerEngine;
            _timeMachine = timeMachine;
            _galleryEngine = galleryEngine;
            _overlayHud = overlayHud;

            _listener = new TcpListener(IPAddress.Loopback, _port);
        }

        public void Start()
        {
            _running = true;
            _listener.Start();
            _serverThread = new Thread(ListenLoop);
            _serverThread.IsBackground = true;
            _serverThread.Name = "AetherLocalBridge";
            _serverThread.Start();
        }

        private void ListenLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(delegate { HandleClient(client); });
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 15000;
                try
                {
                    NetworkStream ns = client.GetStream();
                    string method;
                    string urlPath;
                    string bodyText;
                    if (!TryReadHttpRequest(ns, out method, out urlPath, out bodyText))
                        return;

                    if (urlPath.StartsWith("/api/"))
                    {
                        HandleApi(ns, urlPath, bodyText);
                    }
                    else
                    {
                        ServeStaticUi(ns, urlPath);
                    }
                }
                catch (Exception ex)
                {
                    try
                    {
                        Dictionary<string, object> err = new Dictionary<string, object>();
                        err["ok"] = false;
                        err["error"] = ex.Message;
                        WriteJsonResponse(client.GetStream(), 500, err);
                    }
                    catch { }
                }
            }
        }

        private static bool TryReadHttpRequest(NetworkStream ns, out string method, out string urlPath, out string bodyText)
        {
            method = "GET";
            urlPath = "/";
            bodyText = "";

            MemoryStream headerBuf = new MemoryStream();
            int prev3 = -1, prev2 = -1, prev1 = -1;
            bool foundEnd = false;
            while (headerBuf.Length < 65536)
            {
                int b = ns.ReadByte();
                if (b < 0) break;
                headerBuf.WriteByte((byte)b);
                if (prev3 == '\r' && prev2 == '\n' && prev1 == '\r' && b == '\n')
                {
                    foundEnd = true;
                    break;
                }
                prev3 = prev2;
                prev2 = prev1;
                prev1 = b;
            }
            if (!foundEnd) return false;

            string headerStr = Encoding.ASCII.GetString(headerBuf.ToArray());
            string[] lines = headerStr.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return false;

            string[] reqParts = lines[0].Split(' ');
            if (reqParts.Length < 2) return false;
            method = reqParts[0].Trim().ToUpperInvariant();
            string rawTarget = reqParts[1].Trim();
            int qIdx = rawTarget.IndexOf('?');
            urlPath = qIdx >= 0 ? rawTarget.Substring(0, qIdx) : rawTarget;

            int contentLength = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    string hName = lines[i].Substring(0, colon).Trim();
                    string hVal = lines[i].Substring(colon + 1).Trim();
                    if (hName.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(hVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength);
                }
            }

            if (contentLength > 0)
            {
                byte[] bodyBytes = new byte[contentLength];
                int totalRead = 0;
                while (totalRead < contentLength)
                {
                    int r = ns.Read(bodyBytes, totalRead, contentLength - totalRead);
                    if (r <= 0) break;
                    totalRead += r;
                }
                bodyText = Encoding.UTF8.GetString(bodyBytes, 0, totalRead);
            }

            return true;
        }

        private void ServeStaticUi(NetworkStream ns, string urlPath)
        {
            string rel = Uri.UnescapeDataString(urlPath.TrimStart('/'));
            if (string.IsNullOrEmpty(rel)) rel = "index.html";

            string ext = Path.GetExtension(rel).ToLowerInvariant();
            string contentType = "application/octet-stream";
            if (ext == ".html") contentType = "text/html; charset=utf-8";
            else if (ext == ".css") contentType = "text/css; charset=utf-8";
            else if (ext == ".js") contentType = "application/javascript; charset=utf-8";
            else if (ext == ".svg") contentType = "image/svg+xml";
            else if (ext == ".json") contentType = "application/json; charset=utf-8";

            if (!string.IsNullOrEmpty(_uiRoot) && Directory.Exists(_uiRoot))
            {
                string diskRel = rel.Replace('/', Path.DirectorySeparatorChar);
                string full = Path.GetFullPath(Path.Combine(_uiRoot, diskRel));
                if (full.StartsWith(Path.GetFullPath(_uiRoot), StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                {
                    WriteHttpResponse(ns, 200, contentType, File.ReadAllBytes(full));
                    return;
                }
            }

            string resKey = "UI." + rel.Replace('/', '.').Replace('\\', '.');
            using (Stream resStream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream(resKey))
            {
                if (resStream != null)
                {
                    using (MemoryStream ms = new MemoryStream())
                    {
                        resStream.CopyTo(ms);
                        WriteHttpResponse(ns, 200, contentType, ms.ToArray());
                        return;
                    }
                }
            }

            WriteHttpResponse(ns, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
        }

        private void HandleApi(NetworkStream ns, string path, string bodyText)
        {
            Dictionary<string, object> body = string.IsNullOrEmpty(bodyText)
                ? new Dictionary<string, object>()
                : ((JsonLite.Parse(bodyText) as Dictionary<string, object>) ?? new Dictionary<string, object>());

            if (path == "/api/status")
            {
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["appName"] = "AetherSave Studio";
                res["version"] = "1.3.0";
                res["profiles"] = _profiles;
                res["activeCheats"] = _trainerEngine.GetActiveCheats();
                res["lastHotkeyEvent"] = _trainerEngine.GetLastHotkeyEvent();
                res["tacticalSpeed"] = _trainerEngine.GetCurrentTacticalSpeed();
                res["overlayVisible"] = (_overlayHud != null && !_overlayHud.IsDisposed && _overlayHud.Visible);
                res["watchedPath"] = _timeMachine.GetWatchedTarget();
                res["snapshotCount"] = _timeMachine.ListSnapshots().Count;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/discover")
            {
                List<Dictionary<string, object>> found = ProfileManager.AutoDiscoverLocalSaves(_profiles);
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["saves"] = found;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/save/browse")
            {
                string picked = ShowNativeOpenFileDialog(GetStr(body, "initialDir"));
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["filePath"] = picked ?? "";
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/save/browse-folder")
            {
                string picked = ShowNativeFolderDialog();
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["folderPath"] = picked ?? "";
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/save/reveal")
            {
                string target = Environment.ExpandEnvironmentVariables(GetStr(body, "path"));
                if (!string.IsNullOrEmpty(target))
                {
                    if (File.Exists(target))
                        System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + target + "\"");
                    else if (Directory.Exists(target))
                        System.Diagnostics.Process.Start("explorer.exe", "\"" + target + "\"");
                }
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/save/open")
            {
                string filePath = GetStr(body, "filePath");
                string customPass = GetStr(body, "password");
                string profileId = GetStr(body, "profileId");
                string base64Upload = GetStr(body, "base64Data");
                string uploadName = GetStr(body, "fileName");

                if (string.IsNullOrEmpty(filePath) && !string.IsNullOrEmpty(base64Upload))
                {
                    string safeName = Path.GetFileName(string.IsNullOrEmpty(uploadName) ? "dropped_save.dat" : uploadName);
                    filePath = Path.Combine(_stagingDir, safeName);
                    File.WriteAllBytes(filePath, Convert.FromBase64String(base64Upload));
                }

                filePath = Environment.ExpandEnvironmentVariables(filePath);
                SaveDocument doc = _saveEngine.LoadSaveFile(filePath, customPass, profileId);

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["document"] = doc;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/save/apply")
            {
                string docId = GetStr(body, "documentId");
                SaveDocument existing = _saveEngine.GetLoadedDocument(docId);
                if (existing == null) throw new InvalidOperationException("No active save loaded.");

                BackupSnapshotInfo bak = _timeMachine.CreateSnapshot(existing.FilePath, "Auto Pre-Edit Backup (" + existing.FileName + ")");

                Dictionary<string, string> updates = new Dictionary<string, string>();
                Dictionary<string, object> rawUpdates = body != null && body.ContainsKey("updates") ? (body["updates"] as Dictionary<string, object>) : null;
                if (rawUpdates != null)
                {
                    foreach (KeyValuePair<string, object> kv in rawUpdates)
                        updates[kv.Key] = Convert.ToString(kv.Value);
                }

                SaveDocument updated = _saveEngine.ApplyEditsAndSave(docId, updates, existing.FilePath);
                updated.LastBackupPath = bak.BackupFilePath;

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["document"] = updated;
                res["backup"] = bak;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/save/crack-es3")
            {
                string gameDir = Environment.ExpandEnvironmentVariables(GetStr(body, "gameFolderPath"));
                string es3File = Environment.ExpandEnvironmentVariables(GetStr(body, "sampleEs3Path"));
                string key = _saveEngine.AutoCrackEs3KeyFromGameFolder(gameDir, es3File);
                string realSaveFolder = UniversalSaveEngine.TryLocateRealUnitySaveFolderFromGameDir(gameDir);

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = !string.IsNullOrEmpty(key);
                res["key"] = key ?? "";
                res["realSaveFolder"] = realSaveFolder ?? "";
                res["message"] = !string.IsNullOrEmpty(key)
                    ? ("BERHASIL! Password enkripsi .ES3 ditemukan: " + key)
                    : "Password .ES3 yang cocok tidak ditemukan di folder tersebut (pastikan memilih folder utama tempat .exe game berada).";
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/save/batch-unlock-gallery")
            {
                string docId = GetStr(body, "documentId");
                SaveDocument existing = _saveEngine.GetLoadedDocument(docId);
                if (existing == null) throw new InvalidOperationException("Pilih file save terlebih dahulu.");

                Dictionary<string, string> updates = _galleryEngine.BatchFindGalleryUnlockUpdates(existing);
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["unlockedCount"] = updates.Count;
                res["updates"] = updates;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/gallery/inspect-folder")
            {
                string folder = Environment.ExpandEnvironmentVariables(GetStr(body, "folderPath"));
                Dictionary<string, object> info = _galleryEngine.InspectGameFolder(folder);
                info["ok"] = true;
                WriteJsonResponse(ns, 200, info);
                return;
            }

            if (path == "/api/gallery/unlock-folder")
            {
                string folder = Environment.ExpandEnvironmentVariables(GetStr(body, "folderPath"));
                bool remove = GetBool(body, "remove");
                Dictionary<string, object> outRes = _galleryEngine.ExecuteFolderUnlock(folder, remove);
                WriteJsonResponse(ns, 200, outRes);
                return;
            }

            if (path == "/api/gallery/unity-registry")
            {
                List<Dictionary<string, object>> regGames = _galleryEngine.ScanUnityRegistryGames();
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["games"] = regGames;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/gallery/unlock-registry")
            {
                string subKey = GetStr(body, "registrySubKey");
                int count = _galleryEngine.UnlockUnityRegistryFlags(subKey, _stagingDir);
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["unlockedCount"] = count;
                res["message"] = count > 0
                    ? ("Berhasil membuka " + count + " flag Galeri/Unlock di Registry game ini!")
                    : "Semua flag Galeri di Registry sudah bernilai aktif (atau game ini menyimpan galeri di file save).";
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/trainer/processes")
            {
                bool showAll = GetBool(body, "showAll");
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["processes"] = _trainerEngine.ListCandidateProcesses(showAll);
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/trainer/scan-first")
            {
                int pid = (int)GetLong(body, "pid");
                string vType = GetStr(body, "valueType");
                string val = GetStr(body, "value");
                string mode = GetStr(body, "mode");
                int total;
                List<MemoryScanHit> hits = _trainerEngine.FirstScan(pid, vType, val, out total, mode);

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["totalHits"] = total;
                res["hits"] = hits;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/trainer/scan-next")
            {
                string mode = GetStr(body, "mode");
                string val = GetStr(body, "value");
                int total;
                List<MemoryScanHit> hits = _trainerEngine.NextScan(mode, val, out total);

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["totalHits"] = total;
                res["hits"] = hits;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/trainer/scan-aob")
            {
                int pid = (int)GetLong(body, "pid");
                string pattern = GetStr(body, "pattern");
                List<string> addrs = _trainerEngine.ScanAobPattern(pid, pattern, 20);

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["addresses"] = addrs;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/trainer/write-once")
            {
                int pid = (int)GetLong(body, "pid");
                long addr = ParseHexOrDecAddress(GetStr(body, "address"));
                string vType = GetStr(body, "valueType");
                string targetVal = GetStr(body, "targetValue");
                bool wrote = _trainerEngine.WriteMemoryValue(pid, addr, vType, targetVal);

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = wrote;
                if (!wrote) res["error"] = "Gagal menulis nilai ke alamat memori tersebut.";
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/trainer/cheat-add")
            {
                int pid = (int)GetLong(body, "pid");
                string label = GetStr(body, "label");
                string addrStr = GetStr(body, "address");
                long addr = ParseHexOrDecAddress(addrStr);
                string vType = GetStr(body, "valueType");
                string targetVal = GetStr(body, "targetValue");
                bool freeze = GetBool(body, "freeze");
                string hotkey = GetStr(body, "hotkey");

                ActiveCheatEntry entry = _trainerEngine.AddOrUpdateCheat(pid, label, addr, vType, targetVal, freeze, hotkey);
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["cheat"] = entry;
                res["activeCheats"] = _trainerEngine.GetActiveCheats();
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/trainer/cheat-toggle")
            {
                string id = GetStr(body, "id");
                string newVal = GetStr(body, "targetValue");
                bool? force = null;
                if (body != null && body.ContainsKey("freeze") && body["freeze"] is bool)
                    force = (bool)body["freeze"];

                _trainerEngine.ToggleCheatById(id, force, newVal);
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["activeCheats"] = _trainerEngine.GetActiveCheats();
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/trainer/cheat-remove")
            {
                string id = GetStr(body, "id");
                _trainerEngine.RemoveCheat(id);
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["activeCheats"] = _trainerEngine.GetActiveCheats();
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/trainer/speed")
            {
                int pid = (int)GetLong(body, "pid");
                double speed = 1.0;
                if (body != null && body.ContainsKey("speed") && body["speed"] != null)
                    double.TryParse(Convert.ToString(body["speed"], CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out speed);

                double applied = _trainerEngine.SetTacticalSpeed(pid, speed);
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["tacticalSpeed"] = applied;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/trainer/overlay")
            {
                bool vis = false;
                if (_overlayHud != null && !_overlayHud.IsDisposed)
                {
                    _overlayHud.Invoke(new MethodInvoker(delegate
                    {
                        vis = _overlayHud.ToggleOverlay();
                    }));
                }
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["overlayVisible"] = vis;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/trainer/preset-save")
            {
                string procName = GetStr(body, "processName");
                int count = _trainerEngine.SaveCheatsPreset(procName);
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["savedCount"] = count;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/trainer/preset-load")
            {
                int pid = (int)GetLong(body, "pid");
                string procName = GetStr(body, "processName");
                int count = _trainerEngine.LoadCheatsPreset(pid, procName);
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["loadedCount"] = count;
                res["activeCheats"] = _trainerEngine.GetActiveCheats();
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/timemachine/list")
            {
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["watchedPath"] = _timeMachine.GetWatchedTarget();
                res["snapshots"] = _timeMachine.ListSnapshots();
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/timemachine/snapshot")
            {
                string target = GetStr(body, "targetPath");
                if (string.IsNullOrEmpty(target)) target = _timeMachine.GetWatchedTarget();
                string label = GetStr(body, "label");
                BackupSnapshotInfo snap = _timeMachine.CreateSnapshot(target, label);

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["snapshot"] = snap;
                res["snapshots"] = _timeMachine.ListSnapshots();
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/timemachine/restore")
            {
                string id = GetStr(body, "id");
                BackupSnapshotInfo restored = _timeMachine.RestoreSnapshot(id);

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["restored"] = restored;
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/timemachine/watch")
            {
                string target = GetStr(body, "targetPath");
                bool autoWatch = GetBool(body, "autoWatch");
                _timeMachine.ConfigureWatcher(target, autoWatch);

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["watchedPath"] = _timeMachine.GetWatchedTarget();
                WriteJsonResponse(ns, 200, res);
                return;
            }

            if (path == "/api/app/shutdown")
            {
                _trainerEngine.ForceResumeTacticalTarget();
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                WriteJsonResponse(ns, 200, res);
                if (OnShutdownRequested != null)
                    ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(120); OnShutdownRequested(); });
                return;
            }

            Dictionary<string, object> notFound = new Dictionary<string, object>();
            notFound["ok"] = false;
            notFound["error"] = "Unknown API endpoint: " + path;
            WriteJsonResponse(ns, 404, notFound);
        }

        private static void WriteJsonResponse(NetworkStream ns, int statusCode, object payload)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(JsonLite.Stringify(payload, false));
            WriteHttpResponse(ns, statusCode, "application/json; charset=utf-8", bytes);
        }

        private static void WriteHttpResponse(NetworkStream ns, int statusCode, string contentType, byte[] body)
        {
            string reason = statusCode == 200 ? "OK" : (statusCode == 404 ? "Not Found" : "Internal Server Error");
            StringBuilder hdr = new StringBuilder();
            hdr.Append("HTTP/1.1 ").Append(statusCode).Append(' ').Append(reason).Append("\r\n");
            hdr.Append("Content-Type: ").Append(contentType).Append("\r\n");
            hdr.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            hdr.Append("Cache-Control: no-store\r\n");
            hdr.Append("Connection: close\r\n\r\n");

            byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr.ToString());
            ns.Write(hdrBytes, 0, hdrBytes.Length);
            if (body.Length > 0)
                ns.Write(body, 0, body.Length);
            ns.Flush();
        }

        private static string ShowNativeOpenFileDialog(string initialDir)
        {
            string selected = null;
            Thread sta = new Thread(delegate()
            {
                using (OpenFileDialog ofd = new OpenFileDialog())
                {
                    ofd.Title = "AetherSave — Pilih File Save Game";
                    ofd.Filter =
                        "All Supported Saves (*.*)|*.*|" +
                        "Unity Easy Save 3 (*.es3)|*.es3|" +
                        "Unreal Engine 4/5 & Compressed (*.sav)|*.sav|" +
                        "Ren'Py & Godot Saves (*.save;*.tres)|*.save;*.tres|" +
                        "RPG Maker MV/MZ/XP/VX/Ace (*.rpgsave;*.rmmzsave;*.rvdata2;*.rvdata;*.rxdata)|*.rpgsave;*.rmmzsave;*.rvdata2;*.rvdata;*.rxdata|" +
                        "NaniNovel / JSON / XML / INI (*.nson;*.json;*.xml;*.ini;*.cfg;*.dat)|*.nson;*.json;*.xml;*.ini;*.cfg;*.dat";
                    if (!string.IsNullOrEmpty(initialDir))
                    {
                        string exp = Environment.ExpandEnvironmentVariables(initialDir);
                        if (Directory.Exists(exp)) ofd.InitialDirectory = exp;
                    }
                    if (ofd.ShowDialog() == DialogResult.OK)
                        selected = ofd.FileName;
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            return selected;
        }

        private static string ShowNativeFolderDialog()
        {
            string selected = null;
            Thread sta = new Thread(delegate()
            {
                using (FolderBrowserDialog fbd = new FolderBrowserDialog())
                {
                    fbd.Description = "Pilih Folder Save / Instalasi Game";
                    if (fbd.ShowDialog() == DialogResult.OK)
                        selected = fbd.SelectedPath;
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            return selected;
        }

        private static long ParseHexOrDecAddress(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            s = s.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return Convert.ToInt64(s.Substring(2), 16);
            long dec;
            if (long.TryParse(s, out dec)) return dec;
            return Convert.ToInt64(s, 16);
        }

        private static string GetStr(Dictionary<string, object> d, string k)
        {
            object v; return (d != null && d.TryGetValue(k, out v) && v != null) ? Convert.ToString(v) : "";
        }

        private static long GetLong(Dictionary<string, object> d, string k)
        {
            object v; return (d != null && d.TryGetValue(k, out v) && v != null) ? Convert.ToInt64(v) : 0L;
        }

        private static bool GetBool(Dictionary<string, object> d, string k)
        {
            object v; return (d != null && d.TryGetValue(k, out v) && v is bool) && (bool)v;
        }

        public void Dispose()
        {
            _running = false;
            try { _listener.Stop(); } catch { }
        }
    }
}
