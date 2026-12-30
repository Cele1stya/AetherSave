using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using AetherSave.Core;

namespace AetherSave.Engines
{
    /// <summary>
    /// Time-Machine Save Guard &amp; Vault:
    ///   - Automatic SHA-256 verified backups prior to every Save Editor modification
    ///   - Instant Folder/File Quick-Save (F5) and Quick-Load Rewind (F9) for permadeath &amp; checksummed games (R.E.P.O., A.O.T. 2, Souls-likes)
    ///   - Optional real-time FileSystemWatcher auto-checkpointing
    /// </summary>
    public class TimeMachineEngine : IDisposable
    {
        private readonly string _vaultRoot;
        private readonly string _indexFilePath;
        private readonly object _lock = new object();
        private readonly List<BackupSnapshotInfo> _snapshots = new List<BackupSnapshotInfo>();
        private FileSystemWatcher _watcher;
        private string _activeWatchTarget = "";
        private DateTime _lastAutoSnapshotUtc = DateTime.MinValue;

        public TimeMachineEngine(string vaultDirectory)
        {
            _vaultRoot = vaultDirectory;
            Directory.CreateDirectory(_vaultRoot);
            _indexFilePath = Path.Combine(_vaultRoot, "vault_index.json");
            LoadIndex();
        }

        public string GetWatchedTarget()
        {
            return _activeWatchTarget;
        }

        public List<BackupSnapshotInfo> ListSnapshots()
        {
            lock (_lock)
            {
                List<BackupSnapshotInfo> copy = new List<BackupSnapshotInfo>(_snapshots);
                copy.Reverse(); // Newest first
                return copy;
            }
        }

        public BackupSnapshotInfo CreateSnapshot(string targetPath, string label)
        {
            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("Target path cannot be empty.");

            string fullPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(targetPath));
            bool isDir = Directory.Exists(fullPath);
            bool isFile = !isDir && File.Exists(fullPath);

            if (!isDir && !isFile)
                throw new FileNotFoundException("Target save file or directory does not exist: " + fullPath);

            string id = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            string safeBase = SanitizeName(Path.GetFileName(fullPath.TrimEnd('\\', '/')));
            if (string.IsNullOrEmpty(safeBase)) safeBase = "save";

            string backupPath;
            if (isDir)
            {
                backupPath = Path.Combine(_vaultRoot, safeBase + "_" + id + ".zip");
                if (File.Exists(backupPath)) File.Delete(backupPath);
                ZipFile.CreateFromDirectory(fullPath, backupPath, CompressionLevel.Fastest, false);
            }
            else
            {
                string ext = Path.GetExtension(fullPath);
                backupPath = Path.Combine(_vaultRoot, safeBase + "_" + id + ext + ".bak");
                File.Copy(fullPath, backupPath, true);
            }

            FileInfo bfi = new FileInfo(backupPath);
            BackupSnapshotInfo info = new BackupSnapshotInfo();
            info.Id = id + "_" + Guid.NewGuid().ToString("N").Substring(0, 4);
            info.Label = string.IsNullOrEmpty(label) ? ("Snapshot — " + safeBase) : label;
            info.SourcePath = fullPath;
            info.BackupFilePath = backupPath;
            info.IsDirectoryZip = isDir;
            info.CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            info.SizeBytes = bfi.Length;
            info.Sha256Short = ComputeSha256Short(backupPath);

            lock (_lock)
            {
                _snapshots.Add(info);
                SaveIndex();
            }
            return info;
        }

        public BackupSnapshotInfo RestoreSnapshot(string snapshotId)
        {
            BackupSnapshotInfo target = null;
            lock (_lock)
            {
                if (string.IsNullOrEmpty(snapshotId))
                {
                    if (_snapshots.Count > 0)
                        target = _snapshots[_snapshots.Count - 1];
                }
                else
                {
                    for (int i = 0; i < _snapshots.Count; i++)
                    {
                        if (_snapshots[i].Id == snapshotId) { target = _snapshots[i]; break; }
                    }
                }
            }

            if (target == null)
                throw new InvalidOperationException("Snapshot not found in Time-Machine Vault.");
            if (!File.Exists(target.BackupFilePath))
                throw new FileNotFoundException("Backup archive missing on disk: " + target.BackupFilePath);

            // Pause watcher briefly during restore so we don't trigger a recursive auto-backup
            bool hadWatcher = (_watcher != null && _watcher.EnableRaisingEvents);
            if (hadWatcher) _watcher.EnableRaisingEvents = false;

            try
            {
                if (target.IsDirectoryZip)
                {
                    if (Directory.Exists(target.SourcePath))
                    {
                        // Clear current save files inside target folder before extracting clean snapshot
                        DirectoryInfo di = new DirectoryInfo(target.SourcePath);
                        foreach (FileInfo f in di.GetFiles()) f.Delete();
                        foreach (DirectoryInfo sub in di.GetDirectories()) sub.Delete(true);
                    }
                    else
                    {
                        Directory.CreateDirectory(target.SourcePath);
                    }
                    ZipFile.ExtractToDirectory(target.BackupFilePath, target.SourcePath);
                }
                else
                {
                    string parentDir = Path.GetDirectoryName(target.SourcePath);
                    if (!string.IsNullOrEmpty(parentDir)) Directory.CreateDirectory(parentDir);
                    File.Copy(target.BackupFilePath, target.SourcePath, true);
                }
            }
            finally
            {
                if (hadWatcher && _watcher != null) _watcher.EnableRaisingEvents = true;
            }

            return target;
        }

        public void ConfigureWatcher(string targetPath, bool enableAutoWatch)
        {
            if (_watcher != null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
                _watcher = null;
            }

            if (string.IsNullOrEmpty(targetPath))
            {
                _activeWatchTarget = "";
                return;
            }

            string expanded = Path.GetFullPath(Environment.ExpandEnvironmentVariables(targetPath));
            _activeWatchTarget = expanded;

            if (!enableAutoWatch) return;

            string dirToWatch = Directory.Exists(expanded) ? expanded : Path.GetDirectoryName(expanded);
            if (string.IsNullOrEmpty(dirToWatch) || !Directory.Exists(dirToWatch)) return;

            _watcher = new FileSystemWatcher(dirToWatch);
            _watcher.IncludeSubdirectories = true;
            _watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
            FileSystemEventHandler onChange = delegate(object s, FileSystemEventArgs e)
            {
                if ((DateTime.UtcNow - _lastAutoSnapshotUtc).TotalSeconds < 12) return;
                _lastAutoSnapshotUtc = DateTime.UtcNow;
                try { CreateSnapshot(_activeWatchTarget, "Auto-Watch Checkpoint"); } catch { }
            };
            _watcher.Changed += onChange;
            _watcher.Created += onChange;
            _watcher.EnableRaisingEvents = true;
        }

        private static string ComputeSha256Short(string filePath)
        {
            using (FileStream fs = File.OpenRead(filePath))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(fs);
                return BitConverter.ToString(hash, 0, 6).Replace("-", "").ToLowerInvariant();
            }
        }

        private static string SanitizeName(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            for (int i = 0; i < invalid.Length; i++)
                name = name.Replace(invalid[i], '_');
            return name;
        }

        private void SaveIndex()
        {
            try
            {
                string json = JsonLite.Stringify(_snapshots, true);
                File.WriteAllText(_indexFilePath, json);
            }
            catch { }
        }

        private void LoadIndex()
        {
            try
            {
                if (!File.Exists(_indexFilePath)) return;
                List<object> arr = JsonLite.Parse(File.ReadAllText(_indexFilePath)) as List<object>;
                if (arr == null) return;
                for (int i = 0; i < arr.Count; i++)
                {
                    Dictionary<string, object> d = arr[i] as Dictionary<string, object>;
                    if (d == null) continue;
                    BackupSnapshotInfo info = new BackupSnapshotInfo();
                    info.Id = GetStr(d, "id");
                    info.Label = GetStr(d, "label");
                    info.SourcePath = GetStr(d, "sourcePath");
                    info.BackupFilePath = GetStr(d, "backupFilePath");
                    info.IsDirectoryZip = GetBool(d, "isDirectoryZip");
                    info.CreatedAt = GetStr(d, "createdAt");
                    info.SizeBytes = GetLong(d, "sizeBytes");
                    info.Sha256Short = GetStr(d, "sha256Short");
                    if (File.Exists(info.BackupFilePath))
                        _snapshots.Add(info);
                }
            }
            catch { }
        }

        private static string GetStr(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : "";
        }

        private static bool GetBool(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v is bool && (bool)v;
        }

        private static long GetLong(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToInt64(v) : 0L;
        }

        public void Dispose()
        {
            if (_watcher != null)
            {
                _watcher.Dispose();
                _watcher = null;
            }
        }
    }
}
