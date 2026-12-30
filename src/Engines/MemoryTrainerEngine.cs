using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using AetherSave.Core;

namespace AetherSave.Engines
{
    /// <summary>
    /// Native Win64 Live Process Memory Scanner, AOB Pattern Matcher, 50ms Value Freezer,
    /// and Global In-Game Hotkey Listener (F1..F9) for Offline / Mod-Friendly PC Games.
    /// </summary>
    public class MemoryTrainerEngine : IDisposable
    {
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_VM_READ = 0x0010;
        private const uint PROCESS_VM_WRITE = 0x0020;
        private const uint PROCESS_VM_OPERATION = 0x0008;

        private const uint MEM_COMMIT = 0x1000;
        private const uint PAGE_READWRITE = 0x04;
        private const uint PAGE_WRITECOPY = 0x08;
        private const uint PAGE_EXECUTE_READ = 0x20;
        private const uint PAGE_EXECUTE_READWRITE = 0x40;
        private const uint PAGE_EXECUTE_WRITECOPY = 0x80;
        private const uint PAGE_GUARD = 0x100;
        private const uint PAGE_NOACCESS = 0x01;

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public IntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int dwSize, out IntPtr lpNumberOfBytesRead);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int dwSize, out IntPtr lpNumberOfBytesWritten);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualQueryEx(IntPtr hProcess, IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, IntPtr dwLength);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private struct ScanCandidate
        {
            public long Address;
            public double LastNumericValue;
        }

        private readonly object _lock = new object();
        private readonly List<GameProfile> _profiles;
        private readonly List<ActiveCheatEntry> _activeCheats = new List<ActiveCheatEntry>();
        private List<ScanCandidate> _scanCandidates = new List<ScanCandidate>();
        private int _currentScanPid = 0;
        private string _currentScanType = "int32";
        private bool _running = true;
        private bool _enableBeep = true;
        private Thread _workerThread;
        private readonly bool[] _keyWasDown = new bool[16];
        private string _lastHotkeyEvent = "";

        public Action OnQuickSnapshotHotkey; // F5
        public Action OnQuickRestoreHotkey;  // F9

        public MemoryTrainerEngine(List<GameProfile> profiles, bool enableBackgroundLoops = true)
        {
            _profiles = profiles ?? new List<GameProfile>();
            _enableBeep = enableBackgroundLoops;
            if (enableBackgroundLoops)
            {
                _workerThread = new Thread(BackgroundTrainerLoop);
                _workerThread.IsBackground = true;
                _workerThread.Name = "AetherTrainerLoop";
                _workerThread.Start();
            }
        }

        public string GetLastHotkeyEvent()
        {
            return _lastHotkeyEvent;
        }

        public List<MemoryProcessInfo> ListCandidateProcesses(bool includeSystemNoise)
        {
            Process[] procs = Process.GetProcesses();
            HashSet<string> allNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < procs.Length; i++)
            {
                try { allNames.Add(procs[i].ProcessName); } catch { }
            }

            List<MemoryProcessInfo> result = new List<MemoryProcessInfo>();
            for (int i = 0; i < procs.Length; i++)
            {
                Process p = procs[i];
                try
                {
                    if (p.Id <= 4) continue;
                    string pName = p.ProcessName;
                    if (!includeSystemNoise && AntiCheatGuard.IsSystemNoiseProcess(pName))
                        continue;

                    string safetyStatus;
                    string safetyReason;
                    AntiCheatGuard.EvaluateProcessSafety(p, allNames, out safetyStatus, out safetyReason);

                    string title = "";
                    try { title = p.MainWindowTitle ?? ""; } catch { }
                    long memMb = 0;
                    try { memMb = p.WorkingSet64 / (1024 * 1024); } catch { }

                    // Prioritize processes with windows, decent RAM, or matched game profiles
                    string matchedProfile = MatchProfileByProcessName(pName);
                    if (!includeSystemNoise && string.IsNullOrEmpty(title) && string.IsNullOrEmpty(matchedProfile) && memMb < 40)
                        continue;

                    MemoryProcessInfo info = new MemoryProcessInfo();
                    info.Pid = p.Id;
                    info.Name = pName;
                    info.WindowTitle = title;
                    info.MemoryMb = memMb;
                    info.SafetyStatus = safetyStatus;
                    info.SafetyReason = safetyReason;
                    info.MatchedProfileId = matchedProfile;
                    result.Add(info);
                }
                catch { }
            }

            result.Sort(delegate(MemoryProcessInfo a, MemoryProcessInfo b)
            {
                bool aProf = !string.IsNullOrEmpty(a.MatchedProfileId);
                bool bProf = !string.IsNullOrEmpty(b.MatchedProfileId);
                if (aProf != bProf) return aProf ? -1 : 1;
                bool aWin = !string.IsNullOrEmpty(a.WindowTitle);
                bool bWin = !string.IsNullOrEmpty(b.WindowTitle);
                if (aWin != bWin) return aWin ? -1 : 1;
                return b.MemoryMb.CompareTo(a.MemoryMb);
            });

            return result;
        }

        private string MatchProfileByProcessName(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return "";
            for (int i = 0; i < _profiles.Count; i++)
            {
                if (string.IsNullOrEmpty(_profiles[i].ProcessNames)) continue;
                string[] parts = _profiles[i].ProcessNames.Split(',');
                for (int j = 0; j < parts.Length; j++)
                {
                    if (procName.Equals(parts[j].Trim(), StringComparison.OrdinalIgnoreCase))
                        return _profiles[i].Id;
                }
            }
            return "";
        }

        private void EnsureProcessSafeToAttach(int pid, out string procName)
        {
            Process proc = Process.GetProcessById(pid);
            procName = proc.ProcessName;

            Process[] all = Process.GetProcesses();
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < all.Length; i++)
            {
                try { names.Add(all[i].ProcessName); } catch { }
            }

            string status;
            string reason;
            AntiCheatGuard.EvaluateProcessSafety(proc, names, out status, out reason);
            if (status == "BLOCKED_ANTICHEAT")
                throw new InvalidOperationException("SAFETY BLOCK: " + reason);
        }

        // =====================================================================
        // LIVE VALUE MEMORY SCANNER (FIRST SCAN & NEXT SCAN)
        // =====================================================================

        public List<MemoryScanHit> FirstScan(int pid, string valueType, string targetValueStr, out int totalHits)
        {
            string procName;
            EnsureProcessSafeToAttach(pid, out procName);

            string vType = string.IsNullOrEmpty(valueType) ? "int32" : valueType.ToLowerInvariant();
            double targetNum = double.Parse(targetValueStr, CultureInfo.InvariantCulture);
            int stride = GetTypeSize(vType);

            IntPtr hProc = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);
            if (hProc == IntPtr.Zero)
                throw new InvalidOperationException("Cannot open process PID " + pid + " (Run AetherSave as Administrator for elevated games).");

            List<ScanCandidate> found = new List<ScanCandidate>();
            const int MaxStoredCandidates = 250000;

            try
            {
                long address = 0x10000;
                long maxAddress = 0x7FFFFFFEFFFFL;
                IntPtr mbiSize = new IntPtr(Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION)));
                byte[] chunkBuf = new byte[4 * 1024 * 1024]; // Reusable 4MB scan buffer

                while (address < maxAddress && found.Count < MaxStoredCandidates)
                {
                    MEMORY_BASIC_INFORMATION mbi;
                    IntPtr res = VirtualQueryEx(hProc, new IntPtr(address), out mbi, mbiSize);
                    if (res == IntPtr.Zero) break;

                    long regionBase = mbi.BaseAddress.ToInt64();
                    long regionSize = mbi.RegionSize.ToInt64();
                    if (regionSize <= 0) break;

                    bool isCommitted = (mbi.State == MEM_COMMIT);
                    bool isGuarded = (mbi.Protect & PAGE_GUARD) != 0 || (mbi.Protect & PAGE_NOACCESS) != 0;
                    uint protBase = mbi.Protect & 0xFF;
                    bool isWritableData = (protBase == PAGE_READWRITE || protBase == PAGE_WRITECOPY ||
                                           protBase == PAGE_EXECUTE_READWRITE || protBase == PAGE_EXECUTE_WRITECOPY);

                    if (isCommitted && !isGuarded && isWritableData && regionSize <= 1024L * 1024L * 1024L)
                    {
                        long offset = 0;
                        while (offset < regionSize && found.Count < MaxStoredCandidates)
                        {
                            int toRead = (int)Math.Min(chunkBuf.Length, regionSize - offset);
                            IntPtr bytesReadPtr;
                            if (ReadProcessMemory(hProc, new IntPtr(regionBase + offset), chunkBuf, toRead, out bytesReadPtr))
                            {
                                int bytesRead = bytesReadPtr.ToInt32();
                                ScanBufferForValue(chunkBuf, bytesRead, regionBase + offset, vType, stride, targetNum, found, MaxStoredCandidates);
                            }
                            offset += toRead;
                        }
                    }

                    long nextAddr = regionBase + regionSize;
                    if (nextAddr <= address) break;
                    address = nextAddr;
                }
            }
            finally
            {
                CloseHandle(hProc);
            }

            lock (_lock)
            {
                _currentScanPid = pid;
                _currentScanType = vType;
                _scanCandidates = found;
            }

            totalHits = found.Count;
            return BuildPreviewHits(found, vType, 120);
        }

        private static void ScanBufferForValue(byte[] buf, int len, long baseAddr, string vType, int stride, double target, List<ScanCandidate> output, int maxCap)
        {
            int limit = len - stride;
            if (vType == "int32")
            {
                int targetInt = (int)target;
                for (int i = 0; i <= limit; i += 4)
                {
                    int val = BitConverter.ToInt32(buf, i);
                    if (val == targetInt)
                    {
                        ScanCandidate c;
                        c.Address = baseAddr + i;
                        c.LastNumericValue = val;
                        output.Add(c);
                        if (output.Count >= maxCap) return;
                    }
                }
            }
            else if (vType == "int64")
            {
                long targetLong = (long)target;
                for (int i = 0; i <= limit; i += 8)
                {
                    long val = BitConverter.ToInt64(buf, i);
                    if (val == targetLong)
                    {
                        ScanCandidate c;
                        c.Address = baseAddr + i;
                        c.LastNumericValue = val;
                        output.Add(c);
                        if (output.Count >= maxCap) return;
                    }
                }
            }
            else if (vType == "float")
            {
                float targetF = (float)target;
                float tol = Math.Max(0.01f, Math.Abs(targetF) * 0.0001f);
                for (int i = 0; i <= limit; i += 4)
                {
                    float val = BitConverter.ToSingle(buf, i);
                    if (!float.IsNaN(val) && Math.Abs(val - targetF) <= tol)
                    {
                        ScanCandidate c;
                        c.Address = baseAddr + i;
                        c.LastNumericValue = val;
                        output.Add(c);
                        if (output.Count >= maxCap) return;
                    }
                }
            }
            else if (vType == "double")
            {
                double tol = Math.Max(0.01, Math.Abs(target) * 0.0001);
                for (int i = 0; i <= limit; i += 8)
                {
                    double val = BitConverter.ToDouble(buf, i);
                    if (!double.IsNaN(val) && Math.Abs(val - target) <= tol)
                    {
                        ScanCandidate c;
                        c.Address = baseAddr + i;
                        c.LastNumericValue = val;
                        output.Add(c);
                        if (output.Count >= maxCap) return;
                    }
                }
            }
        }

        public List<MemoryScanHit> NextScan(string mode, string targetValueStr, out int totalHits)
        {
            int pid;
            string vType;
            List<ScanCandidate> prev;
            lock (_lock)
            {
                pid = _currentScanPid;
                vType = _currentScanType;
                prev = new List<ScanCandidate>(_scanCandidates);
            }

            if (pid <= 0 || prev.Count == 0)
            {
                totalHits = 0;
                return new List<MemoryScanHit>();
            }

            string procName;
            EnsureProcessSafeToAttach(pid, out procName);

            string scanMode = string.IsNullOrEmpty(mode) ? "exact" : mode.ToLowerInvariant();
            double targetNum = 0;
            if (scanMode == "exact")
                targetNum = double.Parse(targetValueStr, CultureInfo.InvariantCulture);

            int size = GetTypeSize(vType);
            byte[] buf = new byte[size];
            List<ScanCandidate> filtered = new List<ScanCandidate>();

            IntPtr hProc = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);
            if (hProc == IntPtr.Zero)
                throw new InvalidOperationException("Target process is no longer accessible.");

            try
            {
                for (int i = 0; i < prev.Count; i++)
                {
                    IntPtr readBytes;
                    if (!ReadProcessMemory(hProc, new IntPtr(prev[i].Address), buf, size, out readBytes) || readBytes.ToInt32() != size)
                        continue;

                    double curVal = DecodeNumeric(buf, vType);
                    if (double.IsNaN(curVal)) continue;

                    bool match = false;
                    if (scanMode == "exact")
                        match = Math.Abs(curVal - targetNum) <= (vType == "float" || vType == "double" ? 0.02 : 0.0);
                    else if (scanMode == "increased")
                        match = curVal > prev[i].LastNumericValue;
                    else if (scanMode == "decreased")
                        match = curVal < prev[i].LastNumericValue;
                    else if (scanMode == "changed")
                        match = Math.Abs(curVal - prev[i].LastNumericValue) > 0.0001;
                    else if (scanMode == "unchanged")
                        match = Math.Abs(curVal - prev[i].LastNumericValue) <= 0.0001;

                    if (match)
                    {
                        ScanCandidate updated;
                        updated.Address = prev[i].Address;
                        updated.LastNumericValue = curVal;
                        filtered.Add(updated);
                    }
                }
            }
            finally
            {
                CloseHandle(hProc);
            }

            lock (_lock)
            {
                _scanCandidates = filtered;
            }

            totalHits = filtered.Count;
            return BuildPreviewHits(filtered, vType, 120);
        }

        // =====================================================================
        // AOB (ARRAY OF BYTES) WILDCARD SIGNATURE SCANNER
        // =====================================================================

        public List<string> ScanAobPattern(int pid, string patternHex, int maxResults = 16)
        {
            string procName;
            EnsureProcessSafeToAttach(pid, out procName);

            string[] parts = patternHex.Trim().Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            int[] pattern = new int[parts.Length]; // -1 = wildcard ??
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] == "?" || parts[i] == "??") pattern[i] = -1;
                else pattern[i] = int.Parse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }

            List<string> hits = new List<string>();
            IntPtr hProc = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);
            if (hProc == IntPtr.Zero) return hits;

            try
            {
                long address = 0x10000;
                long maxAddress = 0x7FFFFFFEFFFFL;
                IntPtr mbiSize = new IntPtr(Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION)));
                byte[] buf = new byte[2 * 1024 * 1024];

                while (address < maxAddress && hits.Count < maxResults)
                {
                    MEMORY_BASIC_INFORMATION mbi;
                    if (VirtualQueryEx(hProc, new IntPtr(address), out mbi, mbiSize) == IntPtr.Zero) break;
                    long regionBase = mbi.BaseAddress.ToInt64();
                    long regionSize = mbi.RegionSize.ToInt64();
                    if (regionSize <= 0) break;

                    uint prot = mbi.Protect & 0xFF;
                    bool readable = (mbi.State == MEM_COMMIT) &&
                                    ((mbi.Protect & PAGE_GUARD) == 0) &&
                                    (prot == PAGE_EXECUTE_READ || prot == PAGE_EXECUTE_READWRITE || prot == PAGE_READWRITE);

                    if (readable && regionSize <= 64 * 1024 * 1024)
                    {
                        long offset = 0;
                        while (offset < regionSize && hits.Count < maxResults)
                        {
                            int toRead = (int)Math.Min(buf.Length, regionSize - offset);
                            IntPtr readPtr;
                            if (ReadProcessMemory(hProc, new IntPtr(regionBase + offset), buf, toRead, out readPtr))
                            {
                                int read = readPtr.ToInt32();
                                int limit = read - pattern.Length;
                                for (int i = 0; i <= limit; i++)
                                {
                                    bool ok = true;
                                    for (int p = 0; p < pattern.Length; p++)
                                    {
                                        if (pattern[p] != -1 && buf[i + p] != (byte)pattern[p]) { ok = false; break; }
                                    }
                                    if (ok)
                                    {
                                        hits.Add("0x" + (regionBase + offset + i).ToString("X"));
                                        if (hits.Count >= maxResults) break;
                                    }
                                }
                            }
                            offset += Math.Max(1, toRead - pattern.Length);
                        }
                    }

                    long next = regionBase + regionSize;
                    if (next <= address) break;
                    address = next;
                }
            }
            finally
            {
                CloseHandle(hProc);
            }
            return hits;
        }

        // =====================================================================
        // LIVE MEMORY READ / WRITE & CHEAT FREEZER TABLE
        // =====================================================================

        public string ReadMemoryValue(int pid, long address, string valueType)
        {
            int size = GetTypeSize(valueType);
            byte[] buf = new byte[size];
            IntPtr hProc = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);
            if (hProc == IntPtr.Zero) return "N/A";
            try
            {
                IntPtr read;
                if (!ReadProcessMemory(hProc, new IntPtr(address), buf, size, out read) || read.ToInt32() != size)
                    return "N/A";
                double val = DecodeNumeric(buf, valueType);
                if (valueType == "int32" || valueType == "int64")
                    return ((long)val).ToString(CultureInfo.InvariantCulture);
                return val.ToString("R", CultureInfo.InvariantCulture);
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        public bool WriteMemoryValue(int pid, long address, string valueType, string newValueStr)
        {
            string procName;
            EnsureProcessSafeToAttach(pid, out procName);

            byte[] payload = EncodeNumeric(valueType, newValueStr);
            IntPtr hProc = OpenProcess(PROCESS_VM_WRITE | PROCESS_VM_OPERATION | PROCESS_QUERY_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return false;
            try
            {
                IntPtr written;
                return WriteProcessMemory(hProc, new IntPtr(address), payload, payload.Length, out written) &&
                       written.ToInt32() == payload.Length;
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        public ActiveCheatEntry AddOrUpdateCheat(int pid, string label, long address, string valueType, string targetValue, bool freeze, string hotkey)
        {
            string procName;
            EnsureProcessSafeToAttach(pid, out procName);

            // Immediately write value once
            WriteMemoryValue(pid, address, valueType, targetValue);

            lock (_lock)
            {
                for (int i = 0; i < _activeCheats.Count; i++)
                {
                    if (_activeCheats[i].Pid == pid && _activeCheats[i].Address == address)
                    {
                        _activeCheats[i].Label = label;
                        _activeCheats[i].TargetValue = targetValue;
                        _activeCheats[i].IsFrozen = freeze;
                        _activeCheats[i].Hotkey = hotkey ?? "";
                        return _activeCheats[i];
                    }
                }

                ActiveCheatEntry entry = new ActiveCheatEntry();
                entry.Pid = pid;
                entry.ProcessName = procName;
                entry.Label = string.IsNullOrEmpty(label) ? ("Lock 0x" + address.ToString("X")) : label;
                entry.Address = address;
                entry.AddressHex = "0x" + address.ToString("X");
                entry.ValueType = string.IsNullOrEmpty(valueType) ? "int32" : valueType.ToLowerInvariant();
                entry.TargetValue = targetValue;
                entry.IsFrozen = freeze;
                entry.Hotkey = hotkey ?? "";
                _activeCheats.Add(entry);
                return entry;
            }
        }

        public bool ToggleCheatById(string id, bool? forceState, string newValue)
        {
            lock (_lock)
            {
                for (int i = 0; i < _activeCheats.Count; i++)
                {
                    if (_activeCheats[i].Id == id)
                    {
                        if (!string.IsNullOrEmpty(newValue))
                        {
                            _activeCheats[i].TargetValue = newValue;
                            try { WriteMemoryValue(_activeCheats[i].Pid, _activeCheats[i].Address, _activeCheats[i].ValueType, newValue); } catch { }
                        }
                        if (forceState.HasValue)
                            _activeCheats[i].IsFrozen = forceState.Value;
                        else
                            _activeCheats[i].IsFrozen = !_activeCheats[i].IsFrozen;
                        return true;
                    }
                }
            }
            return false;
        }

        public bool RemoveCheat(string id)
        {
            lock (_lock)
            {
                for (int i = 0; i < _activeCheats.Count; i++)
                {
                    if (_activeCheats[i].Id == id)
                    {
                        _activeCheats.RemoveAt(i);
                        return true;
                    }
                }
            }
            return false;
        }

        public List<ActiveCheatEntry> GetActiveCheats()
        {
            lock (_lock)
            {
                return new List<ActiveCheatEntry>(_activeCheats);
            }
        }

        private void BackgroundTrainerLoop()
        {
            while (_running)
            {
                try
                {
                    // 1. Poll Global Hotkeys F1 (0x70) .. F9 (0x78)
                    for (int k = 0; k < 9; k++)
                    {
                        int vk = 0x70 + k; // VK_F1 = 0x70
                        bool isDown = (GetAsyncKeyState(vk) & 0x8000) != 0;
                        if (isDown && !_keyWasDown[k])
                        {
                            string keyName = "F" + (k + 1);
                            HandleGlobalHotkeyPressed(keyName);
                        }
                        _keyWasDown[k] = isDown;
                    }

                    // 2. Freeze locked memory values every 50ms
                    List<ActiveCheatEntry> snapshot;
                    lock (_lock)
                    {
                        snapshot = new List<ActiveCheatEntry>(_activeCheats);
                    }

                    for (int i = 0; i < snapshot.Count; i++)
                    {
                        ActiveCheatEntry c = snapshot[i];
                        if (!c.IsFrozen || c.Pid <= 0 || c.Address <= 0) continue;
                        try
                        {
                            byte[] bytes = EncodeNumeric(c.ValueType, c.TargetValue);
                            IntPtr hProc = OpenProcess(PROCESS_VM_WRITE | PROCESS_VM_OPERATION, false, c.Pid);
                            if (hProc != IntPtr.Zero)
                            {
                                IntPtr written;
                                WriteProcessMemory(hProc, new IntPtr(c.Address), bytes, bytes.Length, out written);
                                CloseHandle(hProc);
                            }
                        }
                        catch { }
                    }
                }
                catch { }

                Thread.Sleep(50);
            }
        }

        private void HandleGlobalHotkeyPressed(string keyName)
        {
            if (keyName == "F5" && OnQuickSnapshotHotkey != null)
            {
                _lastHotkeyEvent = DateTime.Now.ToString("HH:mm:ss") + " — [F5] Quick Time-Machine Snapshot Created!";
                PlayCueBeep(true);
                ThreadPool.QueueUserWorkItem(delegate { try { OnQuickSnapshotHotkey(); } catch { } });
                return;
            }
            if (keyName == "F9" && OnQuickRestoreHotkey != null)
            {
                _lastHotkeyEvent = DateTime.Now.ToString("HH:mm:ss") + " — [F9] Quick Time-Machine Snapshot Restored!";
                PlayCueBeep(false);
                ThreadPool.QueueUserWorkItem(delegate { try { OnQuickRestoreHotkey(); } catch { } });
                return;
            }

            bool toggledAny = false;
            bool newState = false;
            string label = "";
            lock (_lock)
            {
                for (int i = 0; i < _activeCheats.Count; i++)
                {
                    if (string.Equals(_activeCheats[i].Hotkey, keyName, StringComparison.OrdinalIgnoreCase))
                    {
                        _activeCheats[i].IsFrozen = !_activeCheats[i].IsFrozen;
                        newState = _activeCheats[i].IsFrozen;
                        label = _activeCheats[i].Label;
                        toggledAny = true;
                    }
                }
            }

            if (toggledAny)
            {
                _lastHotkeyEvent = DateTime.Now.ToString("HH:mm:ss") + " — [" + keyName + "] " + label + ": " + (newState ? "ACTIVATED" : "OFF");
                PlayCueBeep(newState);
            }
        }

        private void PlayCueBeep(bool activated)
        {
            if (!_enableBeep) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Console.Beep(activated ? 880 : 440, 85); } catch { }
            });
        }

        private static List<MemoryScanHit> BuildPreviewHits(List<ScanCandidate> list, string vType, int max)
        {
            List<MemoryScanHit> hits = new List<MemoryScanHit>();
            int count = Math.Min(list.Count, max);
            for (int i = 0; i < count; i++)
            {
                MemoryScanHit h = new MemoryScanHit();
                h.Address = list[i].Address;
                h.AddressHex = "0x" + list[i].Address.ToString("X");
                h.ValueType = vType;
                if (vType == "int32" || vType == "int64")
                    h.CurrentValue = ((long)list[i].LastNumericValue).ToString(CultureInfo.InvariantCulture);
                else
                    h.CurrentValue = list[i].LastNumericValue.ToString("R", CultureInfo.InvariantCulture);
                h.PreviousValue = h.CurrentValue;
                hits.Add(h);
            }
            return hits;
        }

        private static int GetTypeSize(string vType)
        {
            switch ((vType ?? "int32").ToLowerInvariant())
            {
                case "int64":
                case "double":
                    return 8;
                default:
                    return 4;
            }
        }

        private static double DecodeNumeric(byte[] buf, string vType)
        {
            switch ((vType ?? "int32").ToLowerInvariant())
            {
                case "int64": return BitConverter.ToInt64(buf, 0);
                case "float": return BitConverter.ToSingle(buf, 0);
                case "double": return BitConverter.ToDouble(buf, 0);
                default: return BitConverter.ToInt32(buf, 0);
            }
        }

        private static byte[] EncodeNumeric(string vType, string valStr)
        {
            switch ((vType ?? "int32").ToLowerInvariant())
            {
                case "int64": return BitConverter.GetBytes(long.Parse(valStr, CultureInfo.InvariantCulture));
                case "float": return BitConverter.GetBytes(float.Parse(valStr, CultureInfo.InvariantCulture));
                case "double": return BitConverter.GetBytes(double.Parse(valStr, CultureInfo.InvariantCulture));
                default: return BitConverter.GetBytes(int.Parse(valStr, CultureInfo.InvariantCulture));
            }
        }

        public void Dispose()
        {
            _running = false;
        }
    }
}
