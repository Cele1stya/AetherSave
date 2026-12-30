using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AetherSave.Core;

namespace AetherSave.Engines
{
    /// <summary>
    /// Native Win64 Live Process Memory Scanner (Exact + Unknown Health-Bar Range + Int16/32/64/Float/Double),
    /// AOB Pattern Matcher, 50ms Value Freezer, Tactical Bullet-Time / Pause Engine (F11),
    /// Free Saved Cheat Tables, and Global In-Game Hotkey Listener (F1..F11).
    /// </summary>
    public class MemoryTrainerEngine : IDisposable
    {
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_VM_READ = 0x0010;
        private const uint PROCESS_VM_WRITE = 0x0020;
        private const uint PROCESS_VM_OPERATION = 0x0008;
        private const uint THREAD_SUSPEND_RESUME = 0x0002;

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
        private static extern IntPtr OpenThread(uint dwDesiredAccess, bool bInheritHandle, uint dwThreadId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint SuspendThread(IntPtr hThread);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int ResumeThread(IntPtr hThread);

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
        private string _savedCheatsFilePath = "";

        // Tactical Bullet-Time / Instant Freeze state (WeMod/Wand-beating zero-injection speed control)
        private int _tacticalPid = 0;
        private double _tacticalSpeed = 1.0;        // 1.0 = Normal, 0.5 = Slow-Mo, 0.25 = Bullet-Time, 0.0 = Tactical Pause
        private double _preferredSlowSpeed = 0.25;  // Used when toggling F11 in-game
        private bool _isCurrentlySuspended = false;

        private bool _running = true;
        private bool _enableBeep = true;
        private Thread _workerThread;
        private Thread _tacticalThread;
        private readonly bool[] _keyWasDown = new bool[16];
        private string _lastHotkeyEvent = "";

        public Action OnQuickSnapshotHotkey;  // F5
        public Action OnQuickRestoreHotkey;   // F9
        public Action OnToggleOverlayHotkey;  // F10

        public MemoryTrainerEngine(List<GameProfile> profiles, bool enableBackgroundLoops = true, string vaultDir = "")
        {
            _profiles = profiles ?? new List<GameProfile>();
            _enableBeep = enableBackgroundLoops;
            if (!string.IsNullOrEmpty(vaultDir))
            {
                Directory.CreateDirectory(vaultDir);
                _savedCheatsFilePath = Path.Combine(vaultDir, "saved_cheats.json");
            }

            if (enableBackgroundLoops)
            {
                _workerThread = new Thread(BackgroundTrainerLoop);
                _workerThread.IsBackground = true;
                _workerThread.Name = "AetherTrainerLoop";
                _workerThread.Start();

                _tacticalThread = new Thread(TacticalBulletTimeLoop);
                _tacticalThread.IsBackground = true;
                _tacticalThread.Name = "AetherBulletTimeLoop";
                _tacticalThread.Start();
            }
        }

        public string GetLastHotkeyEvent()
        {
            return _lastHotkeyEvent;
        }

        public double GetCurrentTacticalSpeed()
        {
            return _tacticalSpeed;
        }

        public int GetTacticalPid()
        {
            return _tacticalPid;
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
        // TACTICAL BULLET-TIME & INSTANT GAME PAUSE (F11) — ZERO DLL INJECTION!
        // =====================================================================

        public double SetTacticalSpeed(int pid, double speedFactor)
        {
            if (speedFactor >= 0.99 || pid <= 0)
            {
                ForceResumeTacticalTarget();
                _tacticalSpeed = 1.0;
                return 1.0;
            }

            if (pid == Process.GetCurrentProcess().Id)
                throw new InvalidOperationException("Cannot suspend AetherSave's own process.");

            string procName;
            EnsureProcessSafeToAttach(pid, out procName);

            if (_tacticalPid != 0 && _tacticalPid != pid)
                ForceResumeTacticalTarget();

            if (speedFactor < 0.0) speedFactor = 0.0;
            _tacticalPid = pid;
            _tacticalSpeed = speedFactor;
            if (speedFactor < 0.99)
                _preferredSlowSpeed = speedFactor;

            if (speedFactor == 0.0)
                SetProcessSuspended(pid, true);

            return _tacticalSpeed;
        }

        public void ForceResumeTacticalTarget()
        {
            int oldPid = _tacticalPid;
            _tacticalSpeed = 1.0;
            _tacticalPid = 0;
            if (oldPid > 0)
            {
                SetProcessSuspended(oldPid, false);
                // Extra resume pass in case a thread had >1 suspend count
                SetProcessSuspended(oldPid, false);
            }
            _isCurrentlySuspended = false;
        }

        private void SetProcessSuspended(int pid, bool suspend)
        {
            if (pid <= 0 || pid == Process.GetCurrentProcess().Id) return;
            try
            {
                Process proc = Process.GetProcessById(pid);
                foreach (ProcessThread pt in proc.Threads)
                {
                    IntPtr hThread = OpenThread(THREAD_SUSPEND_RESUME, false, (uint)pt.Id);
                    if (hThread != IntPtr.Zero)
                    {
                        try
                        {
                            if (suspend) SuspendThread(hThread);
                            else ResumeThread(hThread);
                        }
                        finally
                        {
                            CloseHandle(hThread);
                        }
                    }
                }
                _isCurrentlySuspended = suspend;
            }
            catch
            {
                _isCurrentlySuspended = false;
            }
        }

        private void TacticalBulletTimeLoop()
        {
            while (_running)
            {
                try
                {
                    int pid = _tacticalPid;
                    double spd = _tacticalSpeed;

                    if (pid <= 0 || spd >= 0.99)
                    {
                        if (_isCurrentlySuspended && pid > 0)
                            SetProcessSuspended(pid, false);
                        Thread.Sleep(60);
                        continue;
                    }

                    if (spd <= 0.01)
                    {
                        // Full Tactical Pause (0.0x)
                        if (!_isCurrentlySuspended)
                            SetProcessSuspended(pid, true);
                        Thread.Sleep(60);
                        continue;
                    }

                    // Micro Duty-Cycle Bullet-Time (e.g. 0.5x = 22ms run / 22ms hold; 0.25x = 12ms run / 36ms hold)
                    int cycleMs = 48;
                    int runMs = Math.Max(8, (int)Math.Round(cycleMs * spd));
                    int holdMs = Math.Max(8, cycleMs - runMs);

                    SetProcessSuspended(pid, false);
                    Thread.Sleep(runMs);
                    if (_tacticalPid == pid && _tacticalSpeed < 0.99 && _tacticalSpeed > 0.01)
                    {
                        SetProcessSuspended(pid, true);
                        Thread.Sleep(holdMs);
                    }
                }
                catch
                {
                    Thread.Sleep(60);
                }
            }
        }

        // =====================================================================
        // LIVE VALUE MEMORY SCANNER (EXACT + HEALTH-BAR RANGE + INT16/32/64/FLOAT/DOUBLE)
        // =====================================================================

        public List<MemoryScanHit> FirstScan(int pid, string valueType, string targetValueStr, out int totalHits, string scanMode = "exact")
        {
            string procName;
            EnsureProcessSafeToAttach(pid, out procName);

            string vType = string.IsNullOrEmpty(valueType) ? "int32" : valueType.ToLowerInvariant();
            string mode = string.IsNullOrEmpty(scanMode) ? "exact" : scanMode.ToLowerInvariant();
            int stride = GetTypeSize(vType);

            bool isRangeScan = (mode == "range" || mode == "bar" || (targetValueStr != null && targetValueStr.Contains("..")));
            double minVal = 0;
            double maxVal = 0;
            double targetNum = 0;

            if (isRangeScan)
            {
                if (!string.IsNullOrEmpty(targetValueStr) && targetValueStr.Contains(".."))
                {
                    string[] bounds = targetValueStr.Split(new string[] { ".." }, StringSplitOptions.RemoveEmptyEntries);
                    if (bounds.Length == 2)
                    {
                        minVal = double.Parse(bounds[0].Trim(), CultureInfo.InvariantCulture);
                        maxVal = double.Parse(bounds[1].Trim(), CultureInfo.InvariantCulture);
                    }
                }
                if (maxVal <= minVal)
                {
                    // Smart Health / Stamina / ODM Gas Bar default range (catches both 0.05..1.0 Unity normalized sliders AND 1..2500 HP bars!)
                    minVal = (vType == "float" || vType == "double") ? 0.05 : 1.0;
                    maxVal = 2500.0;
                }
            }
            else
            {
                targetNum = double.Parse(targetValueStr, CultureInfo.InvariantCulture);
            }

            IntPtr hProc = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);
            if (hProc == IntPtr.Zero)
                throw new InvalidOperationException("Cannot open process PID " + pid + " (Run AetherSave as Administrator for elevated games).");

            List<ScanCandidate> found = new List<ScanCandidate>();
            int maxCap = isRangeScan ? 350000 : 250000;

            try
            {
                long address = 0x10000;
                long maxAddress = 0x7FFFFFFEFFFFL;
                IntPtr mbiSize = new IntPtr(Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION)));
                byte[] chunkBuf = new byte[4 * 1024 * 1024];

                while (address < maxAddress && found.Count < maxCap)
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
                        while (offset < regionSize && found.Count < maxCap)
                        {
                            int toRead = (int)Math.Min(chunkBuf.Length, regionSize - offset);
                            IntPtr bytesReadPtr;
                            if (ReadProcessMemory(hProc, new IntPtr(regionBase + offset), chunkBuf, toRead, out bytesReadPtr))
                            {
                                int bytesRead = bytesReadPtr.ToInt32();
                                if (isRangeScan)
                                    ScanBufferForRange(chunkBuf, bytesRead, regionBase + offset, vType, stride, minVal, maxVal, found, maxCap);
                                else
                                    ScanBufferForValue(chunkBuf, bytesRead, regionBase + offset, vType, stride, targetNum, found, maxCap);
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
            if (vType == "int16")
            {
                short targetShort = (short)target;
                for (int i = 0; i <= limit; i += 2)
                {
                    short val = BitConverter.ToInt16(buf, i);
                    if (val == targetShort)
                    {
                        ScanCandidate c; c.Address = baseAddr + i; c.LastNumericValue = val;
                        output.Add(c);
                        if (output.Count >= maxCap) return;
                    }
                }
            }
            else if (vType == "int32")
            {
                int targetInt = (int)target;
                for (int i = 0; i <= limit; i += 4)
                {
                    int val = BitConverter.ToInt32(buf, i);
                    if (val == targetInt)
                    {
                        ScanCandidate c; c.Address = baseAddr + i; c.LastNumericValue = val;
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
                        ScanCandidate c; c.Address = baseAddr + i; c.LastNumericValue = val;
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
                        ScanCandidate c; c.Address = baseAddr + i; c.LastNumericValue = val;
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
                        ScanCandidate c; c.Address = baseAddr + i; c.LastNumericValue = val;
                        output.Add(c);
                        if (output.Count >= maxCap) return;
                    }
                }
            }
        }

        private static void ScanBufferForRange(byte[] buf, int len, long baseAddr, string vType, int stride, double minVal, double maxVal, List<ScanCandidate> output, int maxCap)
        {
            int limit = len - stride;
            if (vType == "int32")
            {
                int minI = (int)minVal;
                int maxI = (int)maxVal;
                for (int i = 0; i <= limit; i += 4)
                {
                    int val = BitConverter.ToInt32(buf, i);
                    if (val >= minI && val <= maxI)
                    {
                        ScanCandidate c; c.Address = baseAddr + i; c.LastNumericValue = val;
                        output.Add(c);
                        if (output.Count >= maxCap) return;
                    }
                }
            }
            else if (vType == "float")
            {
                float minF = (float)minVal;
                float maxF = (float)maxVal;
                for (int i = 0; i <= limit; i += 4)
                {
                    float val = BitConverter.ToSingle(buf, i);
                    if (!float.IsNaN(val) && !float.IsInfinity(val) && val >= minF && val <= maxF)
                    {
                        ScanCandidate c; c.Address = baseAddr + i; c.LastNumericValue = val;
                        output.Add(c);
                        if (output.Count >= maxCap) return;
                    }
                }
            }
            else if (vType == "double")
            {
                for (int i = 0; i <= limit; i += 8)
                {
                    double val = BitConverter.ToDouble(buf, i);
                    if (!double.IsNaN(val) && !double.IsInfinity(val) && val >= minVal && val <= maxVal)
                    {
                        ScanCandidate c; c.Address = baseAddr + i; c.LastNumericValue = val;
                        output.Add(c);
                        if (output.Count >= maxCap) return;
                    }
                }
            }
            else if (vType == "int16")
            {
                short minS = (short)Math.Max(short.MinValue, minVal);
                short maxS = (short)Math.Min(short.MaxValue, maxVal);
                for (int i = 0; i <= limit; i += 2)
                {
                    short val = BitConverter.ToInt16(buf, i);
                    if (val >= minS && val <= maxS)
                    {
                        ScanCandidate c; c.Address = baseAddr + i; c.LastNumericValue = val;
                        output.Add(c);
                        if (output.Count >= maxCap) return;
                    }
                }
            }
            else if (vType == "int64")
            {
                long minL = (long)minVal;
                long maxL = (long)maxVal;
                for (int i = 0; i <= limit; i += 8)
                {
                    long val = BitConverter.ToInt64(buf, i);
                    if (val >= minL && val <= maxL)
                    {
                        ScanCandidate c; c.Address = baseAddr + i; c.LastNumericValue = val;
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
                    if (double.IsNaN(curVal) || double.IsInfinity(curVal)) continue;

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
            int[] pattern = new int[parts.Length];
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
        // LIVE MEMORY READ / WRITE & CHEAT FREEZER TABLE + FREE SAVED MODS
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
                if (valueType == "int16" || valueType == "int32" || valueType == "int64")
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

        /// <summary>
        /// Saves all active cheats for a game process name to disk for free (unlike WeMod/Wand Pro paywalled "Saved Mods"!).
        /// </summary>
        public int SaveCheatsPreset(string processName)
        {
            if (string.IsNullOrEmpty(_savedCheatsFilePath) || string.IsNullOrEmpty(processName)) return 0;

            List<ActiveCheatEntry> forGame = new List<ActiveCheatEntry>();
            lock (_lock)
            {
                for (int i = 0; i < _activeCheats.Count; i++)
                {
                    if (string.Equals(_activeCheats[i].ProcessName, processName, StringComparison.OrdinalIgnoreCase))
                        forGame.Add(_activeCheats[i]);
                }
            }

            Dictionary<string, object> allSaved = LoadRawSavedCheatsMap();
            List<object> serializedList = new List<object>();
            for (int i = 0; i < forGame.Count; i++)
            {
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["label"] = forGame[i].Label;
                item["addressHex"] = forGame[i].AddressHex;
                item["valueType"] = forGame[i].ValueType;
                item["targetValue"] = forGame[i].TargetValue;
                item["hotkey"] = forGame[i].Hotkey;
                item["isFrozen"] = forGame[i].IsFrozen;
                serializedList.Add(item);
            }
            allSaved[processName.ToLowerInvariant()] = serializedList;
            File.WriteAllText(_savedCheatsFilePath, JsonLite.Stringify(allSaved, true), new UTF8Encoding(false));
            return forGame.Count;
        }

        public int LoadCheatsPreset(int pid, string processName)
        {
            if (string.IsNullOrEmpty(_savedCheatsFilePath) || !File.Exists(_savedCheatsFilePath) || string.IsNullOrEmpty(processName))
                return 0;

            Dictionary<string, object> allSaved = LoadRawSavedCheatsMap();
            object listObj;
            if (!allSaved.TryGetValue(processName.ToLowerInvariant(), out listObj)) return 0;
            List<object> list = listObj as List<object>;
            if (list == null || list.Count == 0) return 0;

            int restored = 0;
            for (int i = 0; i < list.Count; i++)
            {
                Dictionary<string, object> d = list[i] as Dictionary<string, object>;
                if (d == null) continue;
                string addrHex = d.ContainsKey("addressHex") ? Convert.ToString(d["addressHex"]) : "";
                if (string.IsNullOrEmpty(addrHex)) continue;
                long addr = addrHex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? Convert.ToInt64(addrHex.Substring(2), 16)
                    : Convert.ToInt64(addrHex, 16);

                string lbl = d.ContainsKey("label") ? Convert.ToString(d["label"]) : "Saved Cheat";
                string vt = d.ContainsKey("valueType") ? Convert.ToString(d["valueType"]) : "int32";
                string tv = d.ContainsKey("targetValue") ? Convert.ToString(d["targetValue"]) : "999";
                string hk = d.ContainsKey("hotkey") ? Convert.ToString(d["hotkey"]) : "F1";
                // Restore as OFF initially so user can verify or press F1-F8 safely in case ASLR shifted dynamic heap addresses
                AddOrUpdateCheat(pid, lbl, addr, vt, tv, false, hk);
                restored++;
            }
            return restored;
        }

        private Dictionary<string, object> LoadRawSavedCheatsMap()
        {
            try
            {
                if (!string.IsNullOrEmpty(_savedCheatsFilePath) && File.Exists(_savedCheatsFilePath))
                {
                    Dictionary<string, object> d = JsonLite.Parse(File.ReadAllText(_savedCheatsFilePath)) as Dictionary<string, object>;
                    if (d != null) return d;
                }
            }
            catch { }
            return new Dictionary<string, object>();
        }

        private void BackgroundTrainerLoop()
        {
            while (_running)
            {
                try
                {
                    // 1. Poll Global Hotkeys F1 (0x70) .. F11 (0x7A)
                    for (int k = 0; k < 11; k++)
                    {
                        int vk = 0x70 + k; // VK_F1 = 0x70 .. VK_F11 = 0x7A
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
                _lastHotkeyEvent = DateTime.Now.ToString("HH:mm:ss") + " — [F5] Quick Time-Machine Snapshot!";
                PlayCueBeep(true);
                ThreadPool.QueueUserWorkItem(delegate { try { OnQuickSnapshotHotkey(); } catch { } });
                return;
            }
            if (keyName == "F9" && OnQuickRestoreHotkey != null)
            {
                _lastHotkeyEvent = DateTime.Now.ToString("HH:mm:ss") + " — [F9] Quick Time-Machine Rewind!";
                PlayCueBeep(false);
                ThreadPool.QueueUserWorkItem(delegate { try { OnQuickRestoreHotkey(); } catch { } });
                return;
            }
            if (keyName == "F10" && OnToggleOverlayHotkey != null)
            {
                _lastHotkeyEvent = DateTime.Now.ToString("HH:mm:ss") + " — [F10] Toggled In-Game HUD Overlay";
                PlayCueBeep(true);
                try { OnToggleOverlayHotkey(); } catch { }
                return;
            }
            if (keyName == "F11")
            {
                int targetPid = _tacticalPid > 0 ? _tacticalPid : _currentScanPid;
                if (targetPid <= 0)
                {
                    lock (_lock)
                    {
                        if (_activeCheats.Count > 0) targetPid = _activeCheats[0].Pid;
                    }
                }
                if (targetPid > 0)
                {
                    try
                    {
                        if (_tacticalSpeed < 0.99)
                        {
                            SetTacticalSpeed(targetPid, 1.0);
                            _lastHotkeyEvent = DateTime.Now.ToString("HH:mm:ss") + " — [F11] Game Speed: 1.0x Normal";
                            PlayCueBeep(false);
                        }
                        else
                        {
                            double nextSpd = _preferredSlowSpeed >= 0.99 ? 0.25 : _preferredSlowSpeed;
                            SetTacticalSpeed(targetPid, nextSpd);
                            string labelSpd = nextSpd == 0.0 ? "PAUSED" : (nextSpd.ToString("0.##") + "x Bullet-Time");
                            _lastHotkeyEvent = DateTime.Now.ToString("HH:mm:ss") + " — [F11] Tactical " + labelSpd;
                            PlayCueBeep(true);
                        }
                    }
                    catch { }
                }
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
                if (vType == "int16" || vType == "int32" || vType == "int64")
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
                case "int16":
                    return 2;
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
                case "int16": return BitConverter.ToInt16(buf, 0);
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
                case "int16": return BitConverter.GetBytes(short.Parse(valStr, CultureInfo.InvariantCulture));
                case "int64": return BitConverter.GetBytes(long.Parse(valStr, CultureInfo.InvariantCulture));
                case "float": return BitConverter.GetBytes(float.Parse(valStr, CultureInfo.InvariantCulture));
                case "double": return BitConverter.GetBytes(double.Parse(valStr, CultureInfo.InvariantCulture));
                default: return BitConverter.GetBytes(int.Parse(valStr, CultureInfo.InvariantCulture));
            }
        }

        public void Dispose()
        {
            _running = false;
            ForceResumeTacticalTarget();
        }
    }
}
