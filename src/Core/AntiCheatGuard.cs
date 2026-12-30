using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace AetherSave.Core
{
    /// <summary>
    /// Ethical & Technical Safety Shield:
    /// Ensures AetherSave Live Memory Trainer strictly operates on Offline / Single-Player / Mod-Friendly games,
    /// blocking attachment to kernel anti-cheat services or competitive PvP / live-service games.
    /// </summary>
    public static class AntiCheatGuard
    {
        private static readonly string[] AntiCheatProcessKeywords = new string[]
        {
            "easyanticheat", "eac_launcher", "beservice", "battleye",
            "vgk", "vgc", "riotclientservices", "ricochet",
            "gameguard", "gamemon", "xhunter1", "hoyokprotect",
            "ace-base", "anti-cheat", "anticheat", "punkbuster", "equ8"
        };

        private static readonly string[] CompetitiveGameBlacklist = new string[]
        {
            "valorant", "valorant-win64-shipping", "cs2", "csgo",
            "fortniteclient-win64-shipping", "r5apex", "rainbowsix",
            "overwatch", "pubg", "tslgame", "destiny2", "cod",
            "genshinimpact", "starrail", "zenlesszonezero", "wuthering waves",
            "client-win64-shipping", "robloxplayerbeta", "league of legends",
            "dota2", "deadbydaylight-win64-shipping", "rustclient", "escapefromtarkov"
        };

        private static readonly HashSet<string> SystemProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "system", "idle", "svchost", "csrss", "wininit", "winlogon",
            "services", "lsass", "smss", "dwm", "explorer", "taskmgr",
            "spoolsv", "sihost", "fontdrvhost", "audiodg", "conhost",
            "powershell", "cmd", "msedge", "chrome", "firefox", "code",
            "antigravity", "aethersave", "devenv", "msbuild", "SearchHost",
            "RuntimeBroker", "ApplicationFrameHost", "StartMenuExperienceHost",
            "ShellExperienceHost", "Widgets", "SecurityHealthService", "MsMpEng"
        };

        public static bool IsSystemNoiseProcess(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return true;
            return SystemProcesses.Contains(processName);
        }

        public static void EvaluateProcessSafety(Process proc, HashSet<string> runningProcessNames, out string status, out string reason)
        {
            string name = "";
            try { name = proc.ProcessName ?? ""; } catch { status = "SYSTEM_PROTECTED"; reason = "Unreadable system process"; return; }

            string lower = name.ToLowerInvariant();

            if (IsSystemNoiseProcess(name))
            {
                status = "SYSTEM_PROTECTED";
                reason = "Windows / System / Browser process";
                return;
            }

            // Check direct anti-cheat binary
            for (int i = 0; i < AntiCheatProcessKeywords.Length; i++)
            {
                if (lower.Contains(AntiCheatProcessKeywords[i]))
                {
                    status = "BLOCKED_ANTICHEAT";
                    reason = "Active Anti-Cheat daemon (" + AntiCheatProcessKeywords[i] + ")";
                    return;
                }
            }

            // Check competitive online game blacklist
            for (int i = 0; i < CompetitiveGameBlacklist.Length; i++)
            {
                if (lower == CompetitiveGameBlacklist[i] || lower.StartsWith(CompetitiveGameBlacklist[i]))
                {
                    status = "BLOCKED_ANTICHEAT";
                    reason = "Competitive / Live-Service online game blocked by AetherSave Ethical Policy";
                    return;
                }
            }

            // Check if an active EAC or BattlEye launcher daemon is currently running alongside games
            if (runningProcessNames != null)
            {
                foreach (string running in runningProcessNames)
                {
                    if (running.IndexOf("easyanticheat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        running.IndexOf("beservice", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        // Warn if global anti-cheat is active while attaching to unknown shipping binaries
                        if (lower.EndsWith("-win64-shipping"))
                        {
                            status = "BLOCKED_ANTICHEAT";
                            reason = "Active EAC/BattlEye session detected on system — close competitive game first";
                            return;
                        }
                    }
                }
            }

            status = "SAFE_OFFLINE";
            reason = "Offline / Local Mod-Friendly Process";
        }
    }
}
