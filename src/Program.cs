using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows.Forms;
using AetherSave.Core;
using AetherSave.Engines;
using AetherSave.Server;

namespace AetherSave
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string baseDir = ResolveProjectRoot();

            int headlessPort = 0;
            if (args != null && args.Length > 0)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--self-test")
                        return SelfTestSuite.RunAllTests(baseDir);

                    if (args[i] == "--generate-samples")
                    {
                        string sDir = Path.Combine(baseDir, "samples");
                        SelfTestSuite.GenerateDemoSamples(sDir);
                        Console.WriteLine("Generated demo save files in: " + sDir);
                        return 0;
                    }

                    if (args[i] == "--headless-port" && i + 1 < args.Length)
                        int.TryParse(args[i + 1], out headlessPort);
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string profilesDir = Path.Combine(baseDir, "profiles");
            string uiDir = Path.Combine(baseDir, "src", "UI");
            if (!Directory.Exists(uiDir))
                uiDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UI");

            string appDataVault = Path.Combine(baseDir, "backups");
            string stagingDir = Path.Combine(appDataVault, "_staging");

            List<GameProfile> profiles = ProfileManager.LoadProfiles(profilesDir);
            UniversalSaveEngine saveEngine = new UniversalSaveEngine(profiles, appDataVault);
            TimeMachineEngine timeMachine = new TimeMachineEngine(appDataVault);
            GalleryUnlockerEngine galleryEngine = new GalleryUnlockerEngine(timeMachine, saveEngine);
            MemoryTrainerEngine trainerEngine = new MemoryTrainerEngine(profiles, true, appDataVault);

            AppDomain.CurrentDomain.ProcessExit += delegate
            {
                try { trainerEngine.ForceResumeTacticalTarget(); } catch { }
            };

            // Wire global in-game F5 / F9 Time-Machine hotkeys
            trainerEngine.OnQuickSnapshotHotkey = delegate
            {
                string watched = timeMachine.GetWatchedTarget();
                if (!string.IsNullOrEmpty(watched))
                    timeMachine.CreateSnapshot(watched, "[F5] In-Game Quick Snapshot");
            };
            trainerEngine.OnQuickRestoreHotkey = delegate
            {
                timeMachine.RestoreSnapshot(null);
            };

            int port = headlessPort > 0 ? headlessPort : FindFreeLoopbackPort();
            string appUrl = "http://127.0.0.1:" + port + "/";

            if (headlessPort > 0)
            {
                System.Threading.ManualResetEvent quitEvent = new System.Threading.ManualResetEvent(false);
                using (AetherServer headlessServer = new AetherServer(port, uiDir, stagingDir, profiles, saveEngine, trainerEngine, timeMachine, galleryEngine, null))
                {
                    headlessServer.OnShutdownRequested = delegate { quitEvent.Set(); };
                    headlessServer.Start();
                    quitEvent.WaitOne(15000);
                }
                trainerEngine.Dispose();
                timeMachine.Dispose();
                return 0;
            }

            using (InGameOverlayForm overlayHud = new InGameOverlayForm(trainerEngine, timeMachine))
            using (AetherServer server = new AetherServer(port, uiDir, stagingDir, profiles, saveEngine, trainerEngine, timeMachine, galleryEngine, overlayHud))
            using (NotifyIcon tray = new NotifyIcon())
            {
                // Ensure handle is created on STA thread so F10 background hotkey & HTTP bridge can toggle safely via BeginInvoke
                IntPtr dummyHandle = overlayHud.Handle;
                overlayHud.Hide();

                trainerEngine.OnToggleOverlayHotkey = delegate
                {
                    if (!overlayHud.IsDisposed)
                        overlayHud.BeginInvoke(new MethodInvoker(delegate { overlayHud.ToggleOverlay(); }));
                };

                server.Start();

                tray.Text = "AetherSave — Universal Save Editor & Live Trainer";
                tray.Icon = SystemIcons.Shield;
                tray.Visible = true;

                ContextMenu trayMenu = new ContextMenu();
                trayMenu.MenuItems.Add("Open AetherSave Studio", delegate { LaunchDesktopAppWindow(appUrl); });
                trayMenu.MenuItems.Add("Toggle In-Game HUD Overlay (F10)", delegate { overlayHud.ToggleOverlay(); });
                trayMenu.MenuItems.Add("-");
                trayMenu.MenuItems.Add("Quick Time-Machine Snapshot (F5)", delegate
                {
                    if (trainerEngine.OnQuickSnapshotHotkey != null) trainerEngine.OnQuickSnapshotHotkey();
                });
                trayMenu.MenuItems.Add("Rewind Latest Snapshot (F9)", delegate
                {
                    if (trainerEngine.OnQuickRestoreHotkey != null) trainerEngine.OnQuickRestoreHotkey();
                });
                trayMenu.MenuItems.Add("-");
                trayMenu.MenuItems.Add("Exit AetherSave", delegate
                {
                    trainerEngine.ForceResumeTacticalTarget();
                    tray.Visible = false;
                    Application.Exit();
                });
                tray.ContextMenu = trayMenu;
                tray.DoubleClick += delegate { LaunchDesktopAppWindow(appUrl); };

                server.OnShutdownRequested = delegate
                {
                    trainerEngine.ForceResumeTacticalTarget();
                    tray.Visible = false;
                    Application.Exit();
                };

                LaunchDesktopAppWindow(appUrl);
                Application.Run();

                trainerEngine.Dispose();
                timeMachine.Dispose();
            }

            return 0;
        }

        private static string ResolveProjectRoot()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            if (Directory.Exists(Path.Combine(exeDir, "profiles")))
                return exeDir;
            DirectoryInfo parent = Directory.GetParent(exeDir);
            if (parent != null && Directory.Exists(Path.Combine(parent.FullName, "profiles")))
                return parent.FullName;
            return exeDir;
        }

        private static int FindFreeLoopbackPort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static void LaunchDesktopAppWindow(string url)
        {
            string[] edgeCandidates = new string[]
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"
            };

            for (int i = 0; i < edgeCandidates.Length; i++)
            {
                if (File.Exists(edgeCandidates[i]))
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = edgeCandidates[i];
                    psi.Arguments = "--app=" + url + " --window-size=1400,900 --disable-extensions";
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    return;
                }
            }

            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }
}
